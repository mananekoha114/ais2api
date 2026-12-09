// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#include "../browser/process.hpp"
#include <algorithm>
#include <cerrno>
#include <cstdint>
#include <cstdlib>
#include <cwchar>
#include <map>
#include <thread>
#ifdef _WIN32
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <sddl.h>
#else
#include <csignal>
#include <sys/wait.h>
#include <unistd.h>
#include <fcntl.h>
#include <poll.h>
extern char **environ;
#endif

namespace ais2api::browser_detail {
using namespace std::chrono_literals;

void prune_browser_logs(const fs::path& directory, std::string_view prefix, std::size_t keep) {
    std::error_code error;
    std::vector<std::pair<fs::file_time_type, fs::path>> logs;
    for (fs::directory_iterator it(directory, error), end; !error && it != end; it.increment(error)) {
        const auto name = path_utf8(it->path().filename());
        if (!name.starts_with(prefix) || !name.ends_with(".log") || !it->is_regular_file(error)) continue;
        logs.emplace_back(it->last_write_time(error), it->path());
    }
    if (logs.size() <= keep) return;
    std::sort(logs.begin(), logs.end(), [](const auto& a, const auto& b) { return a.first > b.first; });
    for (std::size_t i = keep; i < logs.size(); ++i) fs::remove(logs[i].second, error);
}
void pause(std::stop_token token, std::chrono::milliseconds duration) {
    const auto deadline = Clock::now() + duration;
    while (Clock::now() < deadline) { check_cancel(token); std::this_thread::sleep_for(20ms); }
}
std::vector<std::pair<std::string, std::string>> private_environment(const fs::path& private_root) {
    const auto root = fs::absolute(private_root);
    return {{"HOME", path_utf8(root / "home")},           {"XDG_CONFIG_HOME", path_utf8(root / "settings")},
            {"XDG_CACHE_HOME", path_utf8(root / "cache")}, {"XDG_DATA_HOME", path_utf8(root / "files")},
            {"XDG_STATE_HOME", path_utf8(root / "state")}, {"TMPDIR", path_utf8(root / "tmp")}};
}
void OwnedProcess::start(const fs::path& executable, const std::vector<std::string>& args, const fs::path& private_root,
                         const ProcessOptions& options) {
    stop();
    // Build a child-only environment before fork/CreateProcess. Never mutate
    // this multithreaded service's process-wide environment.
    const auto home = fs::absolute(private_root / "home");
    const auto cache = fs::absolute(private_root / "cache");
    const auto settings = fs::absolute(private_root / "settings");
    const auto temporary = fs::absolute(private_root / "tmp");
    const auto data = fs::absolute(private_root / "files");
    const auto state = fs::absolute(private_root / "state");
    for (const auto& directory : {home, cache, settings, temporary, data, state}) secure_directory(directory);
    const auto prefix = std::getenv("PREFIX");
    const bool termux = std::getenv("TERMUX_VERSION") || (prefix && std::string_view(prefix).find("com.termux") != std::string_view::npos);
#ifdef _WIN32
    auto wide = [](const std::string& s) {
        if (s.empty()) return std::wstring{};
        int n = MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, s.data(), static_cast<int>(s.size()), nullptr, 0);
        if (!n) throw Error(500, "browser_launch", "Invalid UTF-8 launch argument");
        std::wstring result(static_cast<std::size_t>(n), L'\0');
        MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, s.data(), static_cast<int>(s.size()), result.data(), n);
        return result;
    };
    auto quote = [](const std::wstring& value) {
        std::wstring result = L"\"";
        unsigned slashes = 0;
        for (wchar_t c : value) {
            if (c == L'\\') { ++slashes; continue; }
            if (c == L'"') { result.append(slashes * 2 + 1, L'\\'); result += c; }
            else { result.append(slashes, L'\\'); result += c; }
            slashes = 0;
        }
        result.append(slashes * 2, L'\\'); result += L'"'; return result;
    };
    std::wstring command = quote(executable.wstring());
    for (const auto& arg : args) command += L" " + quote(wide(arg));
    auto environment_less = [](const std::wstring& a, const std::wstring& b) {
        return CompareStringOrdinal(a.c_str(), static_cast<int>(a.size()), b.c_str(), static_cast<int>(b.size()), TRUE) == CSTR_LESS_THAN;
    };
    std::map<std::wstring, std::wstring, decltype(environment_less)> inherited(environment_less);
    auto raw_environment = GetEnvironmentStringsW();
    if (!raw_environment) throw Error(500, "browser_launch", "Cannot read browser environment");
    for (auto entry = raw_environment; *entry; entry += std::wcslen(entry) + 1) {
        std::wstring value(entry);
        // Hidden drive-current-directory variables begin with '=' (e.g. =C:).
        const auto separator = value.find(L'=', value.front() == L'=' ? 1 : 0);
        if (separator != std::wstring::npos) inherited[value.substr(0, separator)] = value.substr(separator + 1);
    }
    FreeEnvironmentStringsW(raw_environment);
    for (const auto& unset : options.unset_prefixes) {
        const auto name = wide(unset);
        std::erase_if(inherited, [&](const auto& item) {
            return item.first.size() >= name.size() && CompareStringOrdinal(item.first.c_str(), static_cast<int>(name.size()),
                       name.c_str(), static_cast<int>(name.size()), TRUE) == CSTR_EQUAL;
        });
    }
    inherited[L"LOCALAPPDATA"] = cache.wstring();
    inherited[L"APPDATA"] = settings.wstring();
    inherited[L"TEMP"] = temporary.wstring();
    inherited[L"TMP"] = temporary.wstring();
    if (!termux) {
        inherited[L"USERPROFILE"] = home.wstring();
        inherited[L"HOME"] = home.wstring();
        inherited[L"HOMEDRIVE"] = home.root_name().wstring();
        inherited[L"HOMEPATH"] = home.relative_path().empty() ? L"\\" : L"\\" + home.relative_path().wstring();
    }
    for (const auto& [key, value] : options.environment) inherited[wide(key)] = wide(value);
    std::vector<wchar_t> environment;
    for (const auto& [key, value] : inherited) {
        environment.insert(environment.end(), key.begin(), key.end()); environment.push_back(L'=');
        environment.insert(environment.end(), value.begin(), value.end()); environment.push_back(L'\0');
    }
    environment.push_back(L'\0');
    job_ = CreateJobObjectW(nullptr, nullptr);
    if (!job_) throw Error(500, "browser_launch", "CreateJobObject failed");
    JOBOBJECT_EXTENDED_LIMIT_INFORMATION limits{};
    limits.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
    if (!SetInformationJobObject(job_, JobObjectExtendedLimitInformation, &limits, sizeof(limits))) { stop(); throw Error(500, "browser_launch", "Cannot configure browser Job Object"); }
    STARTUPINFOEXW startup{};
    startup.StartupInfo.cb = options.on_output ? sizeof(STARTUPINFOEXW) : sizeof(STARTUPINFOW);
    PROCESS_INFORMATION pi{};
    DWORD flags = CREATE_SUSPENDED | CREATE_NO_WINDOW | CREATE_UNICODE_ENVIRONMENT;
    // The child's ends of the output pipe; the parent closes them on every path.
    HANDLE output_write = nullptr, input = nullptr;
    struct ChildEnds {
        HANDLE& write; HANDLE& input;
        ~ChildEnds() { if (write) CloseHandle(write); if (input) CloseHandle(input); }
    } child_ends{output_write, input};
    std::vector<unsigned char> attributes;
    HANDLE inheritable_handles[2]{};
    if (options.on_output) {
        // Build an owner-only protected DACL for the single-instance local named pipe.
        PSECURITY_DESCRIPTOR pipe_sd = nullptr;
        struct SdGuard {
            PSECURITY_DESCRIPTOR &sd;
            ~SdGuard() { if (sd) LocalFree(sd); }
        } sd_guard{pipe_sd};
        {
            HANDLE token = nullptr;
            if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token)) {
                stop(); throw Error(500, "browser_launch", "Cannot inspect current user token");
            }
            DWORD len = 0;
            GetTokenInformation(token, TokenUser, nullptr, 0, &len);
            std::vector<unsigned char> tok_buf(len);
            const BOOL tok_ok = GetTokenInformation(token, TokenUser, tok_buf.data(), len, &len);
            CloseHandle(token);
            if (!tok_ok) {
                stop(); throw Error(500, "browser_launch", "Cannot read current user SID");
            }
            LPWSTR sid_str = nullptr;
            const auto *user = reinterpret_cast<const TOKEN_USER *>(tok_buf.data());
            if (!ConvertSidToStringSidW(user->User.Sid, &sid_str)) {
                stop(); throw Error(500, "browser_launch", "Cannot format current user SID");
            }
            const std::wstring sddl = std::wstring(L"D:P(A;;GA;;;") + sid_str + L")";
            LocalFree(sid_str);
            if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl.c_str(), SDDL_REVISION_1,
                                                                    &pipe_sd, nullptr)) {
                stop(); throw Error(500, "browser_launch", "Cannot create pipe security descriptor");
            }
        }
        static std::atomic<std::uint64_t> pipe_seq{0};
        const std::wstring pipe_name =
            L"\\\\.\\pipe\\ais2api-proc-" + std::to_wstring(GetCurrentProcessId()) + L"-" +
            std::to_wstring(pipe_seq.fetch_add(1, std::memory_order_relaxed) + 1);
        SECURITY_ATTRIBUTES pipe_sa{sizeof(pipe_sa), pipe_sd, FALSE};
        HANDLE read = CreateNamedPipeW(
            pipe_name.c_str(),
            PIPE_ACCESS_INBOUND | FILE_FLAG_OVERLAPPED | FILE_FLAG_FIRST_PIPE_INSTANCE,
            PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS,
            1, 0, 65536, 0, &pipe_sa);
        if (read == INVALID_HANDLE_VALUE) {
            stop(); throw Error(500, "browser_launch", "Cannot create browser output pipe");
        }
        output_ = read;
        stop_event_ = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        if (!stop_event_) {
            stop(); throw Error(500, "browser_launch", "Cannot create browser reader stop event");
        }
        SECURITY_ATTRIBUTES inheritable{sizeof(inheritable), nullptr, TRUE};
        output_write = CreateFileW(pipe_name.c_str(), GENERIC_WRITE, 0, &inheritable,
                                   OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (output_write == INVALID_HANDLE_VALUE) {
            output_write = nullptr;
            stop(); throw Error(500, "browser_launch", "Cannot connect browser output pipe");
        }
        input = CreateFileW(L"NUL", GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, &inheritable, OPEN_EXISTING, 0, nullptr);
        if (input == INVALID_HANDLE_VALUE) input = nullptr;
        SIZE_T size = 0;
        InitializeProcThreadAttributeList(nullptr, 1, 0, &size);
        attributes.resize(size);
        // Only these two handles reach the child, not every inheritable
        // handle this multithreaded service happens to hold.
        inheritable_handles[0] = input;
        inheritable_handles[1] = output_write;
        auto list = reinterpret_cast<LPPROC_THREAD_ATTRIBUTE_LIST>(attributes.data());
        if (!input || !InitializeProcThreadAttributeList(list, 1, 0, &size)) {
            stop(); throw Error(500, "browser_launch", "Cannot prepare browser output pipe");
        }
        startup.lpAttributeList = list;
        if (!UpdateProcThreadAttribute(list, 0, PROC_THREAD_ATTRIBUTE_HANDLE_LIST, inheritable_handles, sizeof(inheritable_handles), nullptr, nullptr)) {
            DeleteProcThreadAttributeList(list); stop(); throw Error(500, "browser_launch", "Cannot prepare browser output pipe");
        }
        startup.StartupInfo.dwFlags = STARTF_USESTDHANDLES;
        startup.StartupInfo.hStdInput = input;
        startup.StartupInfo.hStdOutput = output_write;
        startup.StartupInfo.hStdError = output_write;
        flags |= EXTENDED_STARTUPINFO_PRESENT;
    }
    const BOOL created = CreateProcessW(executable.c_str(), command.data(), nullptr, nullptr, options.on_output ? TRUE : FALSE, flags,
                                        environment.data(), nullptr, &startup.StartupInfo, &pi);
    if (startup.lpAttributeList) DeleteProcThreadAttributeList(startup.lpAttributeList);
    if (!created) { stop(); throw Error(500, "browser_launch", "CreateProcessW failed"); }
    process_ = pi.hProcess;
    if (!AssignProcessToJobObject(job_, process_)) { TerminateProcess(process_, 1); CloseHandle(pi.hThread); stop(); throw Error(500, "browser_launch", "Cannot assign browser to Job Object"); }
    if (ResumeThread(pi.hThread) == static_cast<DWORD>(-1)) { CloseHandle(pi.hThread); stop(); throw Error(500, "browser_launch", "Cannot resume browser process"); }
    CloseHandle(pi.hThread);
    if (options.on_output) reader_ = std::thread([this, on_output = options.on_output] { read_output(on_output); });
#else
    std::vector<std::string> values{executable.string()};
    values.insert(values.end(), args.begin(), args.end());
    std::vector<char*> argv;
    for (auto& value : values) argv.push_back(value.data());
    argv.push_back(nullptr);
    std::map<std::string, std::string> inherited;
    for (auto entry = ::environ; entry && *entry; ++entry) {
        std::string value(*entry);
        auto separator = value.find('=');
        if (separator != std::string::npos) inherited[value.substr(0, separator)] = value.substr(separator + 1);
    }
    for (const auto& unset : options.unset_prefixes)
        std::erase_if(inherited, [&](const auto& item) { return item.first.starts_with(unset); });
    for (const auto& [key, value] : private_environment(private_root))
        if (key != "HOME" || !termux) inherited[key] = value;
#if defined(__linux__) && !defined(__ANDROID__)
    if (!termux) {
        // Browser runtimes may bind AF_UNIX singleton sockets below TMPDIR. Their
        // 108-byte address limit otherwise breaks portable installs in
        // deeply nested directories. Keep the actual files in this private
        // profile; a held parent directory fd provides a short kernel alias.
        temporary_directory_fd_ = open(temporary.c_str(), O_RDONLY | O_DIRECTORY | O_CLOEXEC);
        if (temporary_directory_fd_ < 0) throw Error(500, "browser_launch", "Cannot open private browser temporary directory");
        const auto alias = "/proc/" + std::to_string(getpid()) + "/fd/" + std::to_string(temporary_directory_fd_);
        if (!fs::is_directory(alias)) throw Error(500, "browser_launch", "Cannot access private browser temporary directory through /proc");
        inherited["TMPDIR"] = alias;
    }
#endif
    for (const auto& [key, value] : options.environment) inherited[key] = value;
    std::vector<std::string> environment;
    for (const auto& [key, value] : inherited) environment.push_back(key + "=" + value);
    std::vector<char*> envp;
    for (auto& value : environment) envp.push_back(value.data());
    envp.push_back(nullptr);
    int output_write = -1;
    if (options.on_output) {
        int ends[2];
        if (pipe(ends) != 0) { stop(); throw Error(500, "browser_launch", "Cannot create browser output pipe"); }
        for (int end : ends) fcntl(end, F_SETFD, FD_CLOEXEC);
        if (const int fl = fcntl(ends[0], F_GETFL); fl >= 0) fcntl(ends[0], F_SETFL, fl | O_NONBLOCK);
        output_ = ends[0];
        output_write = ends[1];
        if (pipe(wake_pipe_) != 0) {
            ::close(output_write);
            stop();
            throw Error(500, "browser_launch", "Cannot create browser wake pipe");
        }
        for (int fd : wake_pipe_) {
            fcntl(fd, F_SETFD, FD_CLOEXEC);
            if (const int fl = fcntl(fd, F_GETFL); fl >= 0) fcntl(fd, F_SETFL, fl | O_NONBLOCK);
        }
    }
    pid_ = fork();
    if (pid_ < 0) {
        if (output_write >= 0) ::close(output_write);
        stop();
        throw Error(500, "browser_launch", "fork failed");
    }
    if (pid_ == 0) {
        if (setsid() < 0) _exit(126);
        if (output_write >= 0 && output_write <= 2) {
            const int moved = fcntl(output_write, F_DUPFD, 3);
            if (moved < 0) _exit(126);
            ::close(output_write);
            output_write = moved;
        }
        int nullfd = open("/dev/null", O_RDWR);
        if (nullfd >= 0) {
            dup2(nullfd, STDIN_FILENO);
            if (output_write < 0) { dup2(nullfd, STDOUT_FILENO); dup2(nullfd, STDERR_FILENO); }
            if (nullfd > 2) ::close(nullfd);
        }
        if (output_write >= 0) {
            dup2(output_write, STDOUT_FILENO);
            dup2(output_write, STDERR_FILENO);
            if (output_write > 2) ::close(output_write);
            for (int fd : {STDOUT_FILENO, STDERR_FILENO}) {
                const int flags = fcntl(fd, F_GETFD);
                if (flags >= 0 && (flags & FD_CLOEXEC)) fcntl(fd, F_SETFD, flags & ~FD_CLOEXEC);
            }
        }
        execve(argv[0], argv.data(), envp.data()); _exit(127);
    }
    if (output_write >= 0) {
        ::close(output_write);
        reader_ = std::thread([this, on_output = options.on_output] { read_output(on_output); });
    }
#endif
}
bool OwnedProcess::alive() {
#ifdef _WIN32
    return process_ && WaitForSingleObject(process_, 0) == WAIT_TIMEOUT;
#else
    if (pid_ <= 0) return false;
    siginfo_t info{};
    // Leave an exited leader unreaped until stop(), preventing PID/group
    // reuse while descendants are still owned by this gateway.
    return waitid(P_PID, static_cast<id_t>(pid_), &info, WEXITED | WNOHANG | WNOWAIT) == 0 && info.si_pid == 0;
#endif
}
void OwnedProcess::stop() noexcept {
#ifdef _WIN32
    if (job_) { CloseHandle(job_); job_ = nullptr; }
    if (process_) { WaitForSingleObject(process_, 5000); CloseHandle(process_); process_ = nullptr; }
#else
    if (pid_ > 0) {
        kill(-pid_, SIGTERM);
        kill(pid_, SIGTERM);
        for (unsigned i = 0; i < 30; ++i) { siginfo_t info{}; if (waitid(P_PID, static_cast<id_t>(pid_), &info, WEXITED | WNOHANG | WNOWAIT) != 0 || info.si_pid) break; std::this_thread::sleep_for(20ms); }
        kill(-pid_, SIGKILL);
        kill(pid_, SIGKILL);
        int status = 0; while (waitpid(pid_, &status, 0) < 0 && errno == EINTR) {}
        pid_ = -1;
    }
    if (temporary_directory_fd_ >= 0) { ::close(temporary_directory_fd_); temporary_directory_fd_ = -1; }
#endif
    stop_reader();
}
// Reads until every writer has exited, or until stop() once the pipe is idle
// (a descendant outside the process group could otherwise hold it open).
void OwnedProcess::read_output(std::function<void(std::string_view)> on_output) {
    std::string pending;
    char buffer[4096];
    auto deliver = [&](bool flush) {
        std::size_t start = 0;
        for (std::size_t end; (end = pending.find('\n', start)) != std::string::npos; start = end + 1) {
            auto line = std::string_view(pending).substr(start, end - start);
            if (!line.empty() && line.back() == '\r') line.remove_suffix(1);
            try { on_output(line); } catch (...) {}
        }
        pending.erase(0, start);
        // An endless line is passed on in pieces instead of growing without bound.
        if (flush ? !pending.empty() : pending.size() >= 64 * 1024) {
            try { on_output(pending); } catch (...) {}
            pending.clear();
        }
    };
    std::optional<Clock::time_point> stop_deadline;
    std::size_t drained_after_stop = 0;
    constexpr std::size_t max_drain_bytes = 64 * 1024;
    constexpr auto max_drain_time = 200ms;
#ifdef _WIN32
    HANDLE read_event = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    struct EventGuard {
        HANDLE h;
        ~EventGuard() { if (h) CloseHandle(h); }
    } read_event_guard{read_event};
    if (!read_event) {
        deliver(true);
        return;
    }
#endif
    for (;;) {
        if (stopping_) {
            if (!stop_deadline) stop_deadline = Clock::now() + max_drain_time;
            if (Clock::now() >= *stop_deadline || drained_after_stop >= max_drain_bytes) break;
        }
#ifdef _WIN32
        if (stopping_) {
            DWORD available = 0;
            if (!PeekNamedPipe(output_, nullptr, 0, nullptr, &available, nullptr) || !available)
                break;
        }
        OVERLAPPED ov{};
        ov.hEvent = read_event;
        ResetEvent(read_event);
        DWORD count = 0;
        const BOOL ok = ReadFile(output_, buffer, sizeof(buffer), &count, &ov);
        if (!ok) {
            const DWORD err = GetLastError();
            if (err != ERROR_IO_PENDING) break;
            if (stopping_) {
                CancelIoEx(output_, &ov);
                if (!GetOverlappedResult(output_, &ov, &count, TRUE) || !count) break;
            } else {
                HANDLE waits[2] = {read_event, stop_event_};
                const DWORD wait_rc =
                    WaitForMultipleObjects(stop_event_ ? 2u : 1u, waits, FALSE, INFINITE);
                if (wait_rc == WAIT_OBJECT_0) {
                    if (!GetOverlappedResult(output_, &ov, &count, FALSE) || !count) break;
                } else {
                    CancelIoEx(output_, &ov);
                    if (!GetOverlappedResult(output_, &ov, &count, TRUE) || !count) {
                        if (stopping_) continue;
                        break;
                    }
                }
            }
        } else if (!count) {
            break;
        }
#else
        if (stopping_) {
            pollfd descriptor{output_, POLLIN, 0};
            const int ready = poll(&descriptor, 1, 0);
            if (ready < 0 && errno == EINTR) continue;
            if (ready <= 0) break;
        } else {
            pollfd descriptors[2] = {{output_, POLLIN, 0}, {wake_pipe_[0], POLLIN, 0}};
            const int ready = poll(descriptors, wake_pipe_[0] >= 0 ? 2 : 1, -1);
            if (ready < 0 && errno == EINTR) continue;
            if (ready < 0) break;
            if (wake_pipe_[0] >= 0 && (descriptors[1].revents & POLLIN) &&
                !(descriptors[0].revents & (POLLIN | POLLHUP | POLLERR))) {
                char drain[16];
                while (::read(wake_pipe_[0], drain, sizeof(drain)) > 0) {}
                continue;
            }
        }
        const auto count = ::read(output_, buffer, sizeof(buffer));
        if (count < 0 && (errno == EINTR || errno == EAGAIN || errno == EWOULDBLOCK)) continue;
        if (count <= 0) break;
#endif
        if (stopping_) drained_after_stop += static_cast<std::size_t>(count);
        pending.append(buffer, static_cast<std::size_t>(count));
        deliver(false);
    }
    deliver(true);
}
void OwnedProcess::stop_reader() noexcept {
    stopping_ = true;
#ifdef _WIN32
    if (stop_event_) SetEvent(stop_event_);
    if (output_) CancelIoEx(output_, nullptr);
#else
    if (wake_pipe_[1] >= 0) {
        const char byte = 1;
        const auto ignored = ::write(wake_pipe_[1], &byte, 1);
        (void)ignored;
    }
#endif
    if (reader_.joinable()) reader_.join();
    stopping_ = false;
#ifdef _WIN32
    if (output_) { CloseHandle(output_); output_ = nullptr; }
    if (stop_event_) { CloseHandle(stop_event_); stop_event_ = nullptr; }
#else
    if (output_ >= 0) { ::close(output_); output_ = -1; }
    for (int &fd : wake_pipe_) {
        if (fd >= 0) { ::close(fd); fd = -1; }
    }
#endif
}
} // namespace ais2api::browser_detail
