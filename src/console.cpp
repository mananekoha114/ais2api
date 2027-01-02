// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
#include "ais2api/console.hpp"
#include "ais2api/logs.hpp"
#include <atomic>
#include <cctype>
#include <cstdio>
#include <ctime>
#include <iostream>
#include <mutex>
#include <optional>
#ifdef _WIN32
#include <windows.h>
#else
#include <unistd.h>
#endif

namespace ais2api::console {
namespace {
std::mutex write_mutex;

int normalize_level_rank(std::string_view level) {
    std::string lower;
    lower.reserve(level.size());
    for (char ch : level)
        lower.push_back(static_cast<char>(std::tolower(static_cast<unsigned char>(ch))));
    return logs::log_level_rank(lower);
}

std::string environment(const char *key) {
#ifdef _WIN32
    std::wstring wide;
    while (*key) wide.push_back(static_cast<wchar_t>(*key++));
    const auto *value = _wgetenv(wide.c_str());
    std::string text;
    // Only ASCII settings are meaningful here.
    for (; value && *value; ++value) text.push_back(*value < 128 ? static_cast<char>(*value) : '?');
    return text;
#else
    const auto *value = std::getenv(key);
    return value ? value : "";
#endif
}

int init_min_level_rank() {
    const auto raw = environment("AIS2API_LOG_LEVEL");
    const auto rank = normalize_level_rank(raw);
    return rank >= 0 ? rank : 1; // default "info"
}

std::atomic<int> min_level_rank_{init_min_level_rank()};
#ifdef _WIN32
HANDLE handle(Stream stream) { return GetStdHandle(stream == Stream::out ? STD_OUTPUT_HANDLE : STD_ERROR_HANDLE); }
#endif
bool interactive(Stream stream) {
#ifdef _WIN32
    DWORD mode = 0;
    const auto h = handle(stream);
    return h && h != INVALID_HANDLE_VALUE && GetConsoleMode(h, &mode);
#else
    return ::isatty(stream == Stream::out ? STDOUT_FILENO : STDERR_FILENO);
#endif
}
// ANSI colors for an interactive console unless NO_COLOR is set.
bool terminal_color(Stream stream) {
    static const auto out = [] {
        if (!interactive(Stream::out) || !environment("NO_COLOR").empty()) return false;
#ifdef _WIN32
        DWORD mode = 0;
        return GetConsoleMode(handle(Stream::out), &mode) &&
               SetConsoleMode(handle(Stream::out), mode | ENABLE_VIRTUAL_TERMINAL_PROCESSING);
#else
        return true;
#endif
    }();
    static const auto err = [] {
        if (!interactive(Stream::err) || !environment("NO_COLOR").empty()) return false;
#ifdef _WIN32
        DWORD mode = 0;
        return GetConsoleMode(handle(Stream::err), &mode) &&
               SetConsoleMode(handle(Stream::err), mode | ENABLE_VIRTUAL_TERMINAL_PROCESSING);
#else
        return true;
#endif
    }();
    return stream == Stream::out ? out : err;
}
bool colored(Stream stream) {
    return format(stream) == Format::text && terminal_color(stream);
}

std::string text_of(const json::object &record, std::string_view key) {
    const auto *value = record.if_contains(key);
    if (!value) return {};
    if (value->is_string()) return std::string(value->as_string());
    if (value->is_null()) return {};
    return json::serialize(*value);
}
std::int64_t integer(const json::object &record, std::string_view key) {
    const auto *value = record.if_contains(key);
    if (value && value->is_int64()) return value->as_int64();
    if (value && value->is_uint64()) return static_cast<std::int64_t>(value->as_uint64());
    if (value && value->is_double()) return static_cast<std::int64_t>(value->as_double());
    return 0;
}
bool flag(const json::object &record, std::string_view key) {
    const auto *value = record.if_contains(key);
    return value && value->is_bool() && value->as_bool();
}
std::string joined(const json::object &record, std::string_view key) {
    const auto *value = record.if_contains(key);
    if (!value || !value->is_array()) return text_of(record, key);
    std::string out;
    for (const auto &item : value->as_array()) {
        if (!out.empty()) out += ", ";
        out += item.is_string() ? std::string(item.as_string()) : json::serialize(item);
    }
    return out;
}
// Keeps a recognizable id prefix such as chatcmpl-1a2b3c4d….
std::string short_id(std::string id) {
    const auto split = id.find_first_of("-_");
    const auto start = split == std::string::npos ? 0 : split + 1;
    if (id.size() > start + 8) id = id.substr(0, start + 8) + "…";
    return id;
}
std::string duration(std::int64_t ms) {
    char buffer[32];
    if (ms < 1000) std::snprintf(buffer, sizeof buffer, "%lldms", static_cast<long long>(ms));
    else if (ms < 60000) std::snprintf(buffer, sizeof buffer, "%.1fs", static_cast<double>(ms) / 1000);
    else std::snprintf(buffer, sizeof buffer, "%lldm%02llds", static_cast<long long>(ms / 60000),
                       static_cast<long long>(ms / 1000 % 60));
    return buffer;
}
std::string size(std::int64_t bytes) {
    char buffer[32];
    if (bytes < 1024) std::snprintf(buffer, sizeof buffer, "%lld B", static_cast<long long>(bytes));
    else if (bytes < 1024 * 1024) std::snprintf(buffer, sizeof buffer, "%.1f KB", static_cast<double>(bytes) / 1024);
    else std::snprintf(buffer, sizeof buffer, "%.1f MB", static_cast<double>(bytes) / (1024 * 1024));
    return buffer;
}
std::string clock_text(std::int64_t seconds) {
    if (seconds <= 0) seconds = unix_seconds();
    const auto time = static_cast<std::time_t>(seconds);
    std::tm local{};
#ifdef _WIN32
    if (localtime_s(&local, &time)) return "--:--:--";
#else
    if (!localtime_r(&time, &local)) return "--:--:--";
#endif
    char buffer[32];
    std::strftime(buffer, sizeof buffer, "%m-%d %H:%M:%S", &local);
    return buffer;
}
// Terminal cells: CJK and fullwidth characters take two.
std::size_t width(std::string_view text) {
    std::size_t cells = 0;
    for (std::size_t i = 0; i < text.size();) {
        const auto lead = static_cast<unsigned char>(text[i]);
        const std::size_t length = lead < 0x80 ? 1 : lead >> 5 == 6 ? 2 : lead >> 4 == 14 ? 3 : 4;
        std::uint32_t code = lead < 0x80 ? lead : lead & (0x3f >> (length - 1));
        for (std::size_t k = 1; k < length && i + k < text.size(); ++k)
            code = code << 6 | (static_cast<unsigned char>(text[i + k]) & 0x3f);
        cells += code >= 0x2e80 && code <= 0xffdc ? 2 : 1;
        i += length;
    }
    return cells;
}
std::string account_problem(const std::string &kind) {
    if (kind == "rate_limit_minute") return "每分钟限额";
    if (kind == "rate_limit_day") return "每日限额";
    if (kind == "rate_limit_model") return "模型限额";
    if (kind == "permission_temporary") return "暂时无权限";
    if (kind == "login_expired") return "登录已过期";
    if (kind == "auth") return "身份校验失败";
    if (kind == "terms_required") return "需确认条款";
    return kind;
}
std::string setup_stage(const std::string &stage) {
    if (stage == "system-check") return "检查系统";
    if (stage == "bundle-check") return "检查整合包";
    if (stage == "download") return "下载浏览器";
    if (stage == "extract") return "解压浏览器";
    if (stage == "verify") return "校验浏览器";
    if (stage == "complete") return "浏览器安装完成";
    if (stage == "model-download") return "下载指纹模型";
    if (stage == "model-install") return "安装指纹模型";
    if (stage == "model-complete") return "指纹模型就绪";
    return stage;
}
enum class Level { info, note, warning, error };
struct Line {
    Level level = Level::info;
    std::string title;
    std::vector<std::string> details;
    void add(std::string value) {
        if (!value.empty()) details.push_back(std::move(value));
    }
};
std::optional<Line> describe(const json::object &r, bool include_routine) {
    const auto event = text_of(r, "event");
    const auto request = short_id(text_of(r, "request_id"));
    const auto account = text_of(r, "account_id").empty() ? "" : "账号 " + short_id(text_of(r, "account_id"));
    Line line;
    if (event == "listening") {
        line.title = "服务已启动";
        line.add("http://" + text_of(r, "bind") + ":" + text_of(r, "port"));
    } else if (event == "stopped") {
        line.title = "服务已停止";
    } else if (event == "http_request") {
        const auto status = integer(r, "status");
        if (status < 400 && !include_routine) return std::nullopt;
        line.level = status >= 500 ? Level::error : status >= 400 ? Level::warning : Level::info;
        line.title = "HTTP " + std::to_string(status);
        const auto category = text_of(r, "category");
        line.add(category == "management" ? "管理接口" : category == "http" ? "数据接口" : category);
        const auto method = text_of(r, "method");
        const auto route = text_of(r, "route");
        if (!method.empty() && !route.empty()) line.add(method + " " + route);
        else if (!route.empty()) line.add(route);
        line.add(text_of(r, "error"));
        if (const auto ms = integer(r, "elapsed_ms"); ms > 0) line.add("耗时 " + duration(ms));
        line.add(request);
    } else if (event == "generation") {
        const auto error = text_of(r, "error");
        const auto attempts = integer(r, "attempts");
        line.add(request);
        line.add(text_of(r, "model"));
        line.add(text_of(r, "backend"));
        if (error.empty()) {
            line.title = "生成完成";
            if (flag(r, "stream")) line.add("流式");
            if (r.contains("ttft_ms")) line.add("首字 " + duration(integer(r, "ttft_ms")));
            line.add("耗时 " + duration(integer(r, "generation_ms") + integer(r, "normalize_ms")));
            if (integer(r, "queue_ms") >= 100) line.add("排队 " + duration(integer(r, "queue_ms")));
            if (r.contains("input_tokens") || r.contains("output_tokens")) {
                std::string tok = "token " + std::to_string(integer(r, "input_tokens")) + "→" +
                                  std::to_string(integer(r, "output_tokens"));
                if (const auto thought = integer(r, "thought_tokens"); thought > 0)
                    tok += "(思考 " + std::to_string(thought) + ")";
                line.add(std::move(tok));
            }
            line.add("输出 " + size(integer(r, "event_bytes")));
            if (attempts > 1) line.add(std::to_string(attempts) + " 次尝试");
        } else if (error == "cancelled") {
            line.level = Level::warning;
            line.title = "生成已取消";
            line.add("耗时 " + duration(integer(r, "generation_ms") + integer(r, "normalize_ms")));
        } else {
            line.level = Level::error;
            line.title = "生成失败";
            line.add(error);
            if (const auto us = integer(r, "upstream_status"); us > 0)
                line.add("上游 HTTP " + std::to_string(us));
            if (!text_of(r, "phase").empty()) line.add("阶段 " + text_of(r, "phase"));
            line.add(text_of(r, "network_detail"));
            if (attempts > 1) line.add(std::to_string(attempts) + " 次尝试");
        }
    } else if (event == "generation_attempt") {
        const auto attempt = integer(r, "attempt");
        line.level = attempt > 1 ? Level::warning : Level::info;
        line.title = attempt > 1 ? "重试生成" : "生成开始";
        line.add(request);
        line.add(account);
        line.add(text_of(r, "model"));
        line.add(text_of(r, "backend"));
        if (!text_of(r, "probed").empty()) line.add("探针 " + account_problem(text_of(r, "probed")));
        if (attempt > 1) line.add("第 " + std::to_string(attempt) + " 次");
    } else if (event == "generation_attempt_failed") {
        const auto action = text_of(r, "action");
        const auto code = text_of(r, "code");
        line.level = (action == "fail" && code != "cancelled") ? Level::error : Level::warning;
        line.title = "尝试失败";
        line.add(request);
        line.add(account);
        line.add(text_of(r, "model"));
        line.add(text_of(r, "backend"));
        if (const auto attempt = integer(r, "attempt"); attempt > 0)
            line.add("第 " + std::to_string(attempt) + " 次");
        line.add(code);
        if (const auto us = integer(r, "upstream_status"); us > 0)
            line.add("上游 HTTP " + std::to_string(us));
        if (const auto rpc = integer(r, "rpc_code"); rpc != 0)
            line.add("RPC " + std::to_string(rpc));
        if (!text_of(r, "phase").empty()) line.add("阶段 " + text_of(r, "phase"));
        line.add(text_of(r, "network_detail"));
        line.add(action);
    } else if (event == "generation_parameters_ignored") {
        line.level = Level::note;
        line.title = "已忽略参数";
        line.add(request);
        line.add(joined(r, "parameters"));
    } else if (event == "upstream_fields_ignored") {
        line.level = Level::note;
        line.title = "已跳过上游字段";
        line.add(request);
        line.add(joined(r, "locations"));
    } else if (event == "template_refresh") {
        line.level = Level::warning;
        line.title = "刷新请求模板";
        line.add(request);
        line.add(account);
        line.add(text_of(r, "code"));
    } else if (event == "session_recovery") {
        line.level = Level::warning;
        line.title = text_of(r, "action") == "restart_browser" ? "重启浏览器" : "重建浏览器会话";
        line.add(request);
        line.add(account);
        line.add(text_of(r, "code"));
    } else if (event == "account_failure") {
        line.level = Level::warning;
        line.title = "账号暂不可用";
        line.add(request);
        line.add(account);
        line.add(account_problem(text_of(r, "kind")));
        line.add(text_of(r, "code"));
        if (flag(r, "cooldown_disabled"))
            line.add("冷却已关闭");
        else if (const auto cd = integer(r, "cooldown_seconds"); cd > 0)
            line.add("冷却 " + std::to_string(cd) + " 秒");
    } else if (event == "upstream_congestion") {
        line.level = Level::warning;
        line.title = "上游模型拥塞";
        line.add(request);
        const auto reason = text_of(r, "reason");
        line.add(reason == "mixed_503_429"     ? "503/429 混出"
                 : reason == "multi_account_429" ? "多账号 429"
                                                 : reason);
        line.add(text_of(r, "code"));
        if (const auto reverted = integer(r, "reverted_accounts"); reverted > 0)
            line.add("免冷却 " + std::to_string(reverted) + " 个账号");
    } else if (event == "upstream_retry") {
        line.level = Level::warning;
        line.title = "上游退避重试";
        line.add(request);
        line.add(account);
        line.add(text_of(r, "code"));
        if (const auto delay_ms = integer(r, "delay_ms"); delay_ms > 0)
            line.add("等待 " + duration(delay_ms));
    } else if (event == "cooldown_probe") {
        line.level = Level::note;
        line.title = "冷却探针放行";
        line.add(request);
        line.add(account);
        line.add(account_problem(text_of(r, "kind")));
    } else if (event == "browser_failure") {
        line.level = Level::error;
        line.title = "浏览器请求失败";
        line.add(request);
        line.add(account);
        line.add(text_of(r, "backend"));
        line.add(text_of(r, "code"));
        if (!text_of(r, "phase").empty()) line.add("阶段 " + text_of(r, "phase"));
        line.add(text_of(r, "network_detail"));
        if (integer(r, "status")) line.add("HTTP " + text_of(r, "status"));
    } else if (event == "tier_skip") {
        line.level = Level::warning;
        line.title = "跳过订阅层级";
        line.add(request);
        line.add(account);
        line.add(text_of(r, "tier"));
        line.add(text_of(r, "code"));
    } else if (event == "backend_switch") {
        line.level = Level::warning;
        line.title = "切换浏览器后端";
        line.add(request);
        line.add(account);
        line.add(text_of(r, "from_backend") + " → " + text_of(r, "to_backend"));
        line.add(text_of(r, "code"));
    } else if (event == "anthropic_parts_dropped") {
        line.level = Level::note;
        line.title = "已丢弃部分内容";
        line.add(request);
        if (const auto n = integer(r, "parts"); n > 0) line.add(std::to_string(n) + " 段");
    } else if (event == "browser_recycled") {
        line.title = "浏览器已回收";
        if (flag(r, "force")) line.add("强制");
    } else if (event == "runtime_leftovers_removed") {
        line.title = "已清理残留配置";
        line.add(text_of(r, "count") + " 个");
    } else if (event == "request_history_error") {
        line.level = Level::error;
        line.title = "请求记录写入失败";
        line.add(request);
        line.add(text_of(r, "code"));
    } else if (event == "spidermonkey_vm") {
        line.title = "WAA 虚拟机就绪";
        line.add(account);
        if (const auto ms = integer(r, "elapsed_ms"); ms > 0) line.add("耗时 " + duration(ms));
    } else if (event == "spidermonkey_vm_refresh_timeout") {
        line.level = Level::warning;
        line.title = "WAA 刷新超时";
        line.add(account);
    } else if (event == "spidermonkey_redirect") {
        line.level = Level::note;
        line.title = "页面重定向";
        if (integer(r, "status")) line.add("HTTP " + text_of(r, "status"));
        line.add(text_of(r, "to"));
    } else if (event == "spidermonkey_interpreter") {
        line.title = "更新 WAA 解释器";
        line.add(text_of(r, "hash"));
    } else if (event == "spidermonkey_identity") {
        line.title = "生成虚拟浏览器身份";
        line.add(account);
        line.add(flag(r, "stored") ? "已保存" : "临时");
    } else if (event == "camoufox_identity") {
        line.title = "生成 Camoufox 身份";
        line.add(account);
        line.add(flag(r, "stored") ? "已保存" : "临时");
    } else if (event == "camoufox_properties_dropped") {
        line.level = Level::warning;
        line.title = "已丢弃不兼容属性";
        line.add(joined(r, "properties"));
    } else if (event == "backend_migrated") {
        line.title = "后端配置已迁移";
        line.add(text_of(r, "from") + " → " + text_of(r, "to"));
        line.add(text_of(r, "count") + " 个账号");
    } else if (event == "cookie_import") {
        line.title = "Cookie 导入完成";
        line.add(text_of(r, "imported_count") + " 个账号");
        line.add("耗时 " + duration(integer(r, "elapsed_ms")));
    } else if (event == "cookie_import_failed") {
        line.level = Level::error;
        line.title = "Cookie 导入失败";
        line.add(text_of(r, "reason"));
        if (integer(r, "status")) line.add("HTTP " + text_of(r, "status"));
        line.add("耗时 " + duration(integer(r, "elapsed_ms")));
    } else if (event == "config_saved") {
        line.title = "配置已保存";
        line.add(flag(r, "restart_required") ? "重启后生效" : "已生效");
    } else if (event == "admin_password_changed") {
        line.title = "管理密码已修改";
    } else if (event == "browser_idle_released") {
        line.title = "浏览器已空闲回收";
        line.add("空闲 " + duration(integer(r, "idle_seconds") * 1000));
    } else if (event == "maintenance_started") {
        const auto action = text_of(r, "action");
        line.title = action == "models.list" ? "开始获取模型列表" : action == "accounts.probe" ? "开始探测账号" : "后台任务开始";
        if (line.title == "后台任务开始") line.add(action);
        line.add(short_id(text_of(r, "operation_id")));
    } else if (event == "maintenance_done") {
        line.title = "后台任务完成";
        line.add(short_id(text_of(r, "operation_id")));
    } else if (event == "maintenance_failed") {
        line.level = Level::error;
        line.title = "后台任务失败";
        line.add(short_id(text_of(r, "operation_id")));
        line.add(text_of(r, "code"));
    } else if (event == "generation_continuation") {
        line.title = "继续生成";
        line.add("第 " + text_of(r, "round") + " 轮");
        line.add(short_id(text_of(r, "request_id")));
    } else if (event == "generation_continuation_retry") {
        line.level = Level::warning;
        line.title = "续接重试";
        line.add("第 " + text_of(r, "round") + " 轮");
        line.add(short_id(text_of(r, "request_id")));
    } else if (event == "generation_stream_terminal") {
        const bool early = flag(r, "early_closed");
        line.level = early ? Level::warning : Level::note;
        line.title = early ? "流式终态提前收尾" : "内容拦截终态";
        line.add(text_of(r, "reason"));
        line.add("前等待 " + duration(integer(r, "idle_before_terminal_ms")));
        line.add("收尾 " + duration(integer(r, "terminal_to_done_ms")));
        line.add(request);
    } else if (event == "output_budget_exceeded") {
        line.level = Level::warning;
        line.title = "输出超过总预算";
        line.add(text_of(r, "output") + " / " + text_of(r, "budget") + " token");
        line.add(short_id(text_of(r, "request_id")));
    } else if (event == "model_discovery_scheduled") {
        line.title = "导入的账号将获取模型列表";
        line.add(text_of(r, "account_id"));
        line.add(short_id(text_of(r, "operation_id")));
    } else if (event == "model_discovery_not_scheduled") {
        line.level = Level::warning;
        line.title = "未能安排获取模型列表";
        line.add(text_of(r, "reason"));
    } else if (event == "journal_rotated") {
        line.title = "日志已轮转";
    } else if (event == "debug_logging_changed") {
        const bool active = flag(r, "active");
        line.level = active ? Level::note : Level::info;
        line.title = active ? "调试日志已开启" : "调试日志已关闭";
        if (const auto dur = integer(r, "duration_seconds"); active && dur > 0)
            line.add(std::to_string(dur) + " 秒");
        const auto reason = text_of(r, "reason");
        if (reason == "expired") line.add("到期自动关闭");
        else if (reason == "manual") line.add("手动操作");
        else line.add(reason);
    } else if (event == "setup_stage") {
        line.title = setup_stage(text_of(r, "stage"));
        line.add(text_of(r, "browser"));
        line.add(text_of(r, "browser_version"));
        line.add(text_of(r, "platform"));
        line.add(text_of(r, "fpgen_model"));
    } else if (event == "setup_download_interrupted") {
        line.level = Level::note;
        line.title = "下载中断，稍后续传";
        line.add(text_of(r, "reason"));
    } else if (event == "setup_download") {
        const auto received = integer(r, "received_bytes"), total = integer(r, "maximum_bytes");
        line.title = "下载中";
        std::string progress = size(received);
        if (total > 0) {
            char percent[16];
            std::snprintf(percent, sizeof percent, "%.0f%%", 100.0 * static_cast<double>(received) / static_cast<double>(total));
            progress += " / " + size(total) + "  " + percent;
        }
        line.add(progress);
    } else {
        line.title = event.empty() ? "日志" : event;
        for (const auto &kv : r)
            if (kv.key() != "event" && kv.key() != "timestamp" && kv.key() != "id" && kv.key() != "level")
                line.add(std::string(kv.key()) + "=" + text_of(r, kv.key()));
    }
    return line;
}
void pretty_into(std::string &out, const json::value &value, std::size_t depth) {
    const std::string indent((depth + 1) * 2, ' '), closing(depth * 2, ' ');
    if (value.is_object() && !value.as_object().empty()) {
        out += "{\n";
        bool first = true;
        for (const auto &kv : value.as_object()) {
            if (!first) out += ",\n";
            first = false;
            out += indent + json::serialize(json::value(kv.key())) + ": ";
            pretty_into(out, kv.value(), depth + 1);
        }
        out += "\n" + closing + "}";
    } else if (value.is_array() && !value.as_array().empty()) {
        out += "[\n";
        bool first = true;
        for (const auto &item : value.as_array()) {
            if (!first) out += ",\n";
            first = false;
            out += indent;
            pretty_into(out, item, depth + 1);
        }
        out += "\n" + closing + "]";
    } else
        out += json::serialize(value);
}
} // namespace

Format choose(std::string_view setting, bool interactive) {
    if (setting == "json") return Format::json;
    if (setting == "text") return Format::text;
    return interactive ? Format::text : Format::json;
}
Format format(Stream stream) {
    static const auto setting = environment("AIS2API_CONSOLE_FORMAT");
    static const auto out = choose(setting, interactive(Stream::out));
    static const auto err = choose(setting, interactive(Stream::err));
    return stream == Stream::out ? out : err;
}
bool is_interactive(Stream stream) { return interactive(stream); }
bool supports_color(Stream stream) { return terminal_color(stream); }
void set_min_level(std::string_view level) {
    const auto rank = normalize_level_rank(level);
    if (rank < 0)
        throw Error(400, "invalid_config", "Log level must be debug, info, warn, or error");
    min_level_rank_.store(rank, std::memory_order_relaxed);
}
std::string_view min_level() {
    switch (min_level_rank_.load(std::memory_order_relaxed)) {
    case 0: return "debug";
    case 1: return "info";
    case 2: return "warn";
    case 3: return "error";
    default: return "info";
    }
}
bool allows_level(std::string_view level) {
    const auto rank = normalize_level_rank(level);
    const int effective = rank >= 0 ? rank : 1;
    return effective >= min_level_rank_.load(std::memory_order_relaxed);
}
void write(Stream stream, std::string_view utf8) {
    if (utf8.empty()) return;
    std::lock_guard lock(write_mutex);
    auto &standard = stream == Stream::out ? std::cout : std::cerr;
    standard.flush();
#ifdef _WIN32
    if (interactive(stream)) {
        const auto count = MultiByteToWideChar(CP_UTF8, 0, utf8.data(), static_cast<int>(utf8.size()), nullptr, 0);
        std::wstring wide(static_cast<std::size_t>(count), L'\0');
        MultiByteToWideChar(CP_UTF8, 0, utf8.data(), static_cast<int>(utf8.size()), wide.data(), count);
        for (std::size_t offset = 0; offset < wide.size();) {
            DWORD written = 0;
            const auto part = static_cast<DWORD>(std::min<std::size_t>(wide.size() - offset, 16384));
            if (!WriteConsoleW(handle(stream), wide.data() + offset, part, &written, nullptr) || !written) return;
            offset += written;
        }
        return;
    }
#endif
    standard.write(utf8.data(), static_cast<std::streamsize>(utf8.size()));
    standard.flush();
}
std::string log_line(const json::object &record, bool color, bool include_routine) {
    auto line = describe(record, include_routine);
    if (!line) return {};
    static constexpr const char *labels[] = {"信息", "提示", "警告", "错误"};
    static constexpr const char *colors[] = {"\x1b[32m", "\x1b[36m", "\x1b[33m", "\x1b[31m"};
    const auto level = static_cast<std::size_t>(line->level);
    std::string out;
    if (color) out += "\x1b[90m";
    out += clock_text(integer(record, "timestamp"));
    out += color ? "\x1b[0m " : " ";
    if (color) out += colors[level];
    out += labels[level];
    if (color) out += "\x1b[0m";
    out += " ";
    if (color && line->level == Level::error) out += "\x1b[1m";
    out += line->title;
    if (color && line->level == Level::error) out += "\x1b[0m";
    if (!line->details.empty())
        for (auto cells = width(line->title); cells < 14; ++cells) out += ' ';
    for (const auto &detail : line->details) out += "  " + detail;
    out += '\n';
    return out;
}
std::string pretty(const json::value &value) {
    std::string out;
    pretty_into(out, value, 0);
    return out;
}
void emit_records(const std::vector<json::object> &records, std::string_view json_lines) {
    const int threshold = min_level_rank_.load(std::memory_order_relaxed);
    auto allowed = [threshold](const json::object &record) {
        return logs::log_level_rank(logs::infer_log_level(record)) >= threshold;
    };
    bool all_allowed = true;
    for (const auto &record : records) {
        if (!allowed(record)) {
            all_allowed = false;
            break;
        }
    }
    if (format(Stream::err) == Format::json) {
        if (all_allowed) return write(Stream::err, json_lines);
        std::string filtered;
        for (const auto &record : records) {
            if (allowed(record)) filtered += json::serialize(record) + '\n';
        }
        return write(Stream::err, filtered);
    }
    std::string text;
    for (const auto &record : records) {
        if (all_allowed || allowed(record)) text += log_line(record, colored(Stream::err));
    }
    write(Stream::err, text);
}
void emit_record(const json::object &record) {
    json::object enriched = record;
    if (!enriched.contains("timestamp")) enriched["timestamp"] = unix_seconds();
    if (const auto *lvl = enriched.if_contains("level");
        !lvl || !lvl->is_string() || !logs::valid_log_level(std::string_view(lvl->as_string())))
        enriched["level"] = logs::infer_log_level(enriched);
    emit_records({enriched}, json::serialize(enriched) + '\n');
}
void emit_result(const json::value &result) {
    write(Stream::out, (format(Stream::out) == Format::text ? pretty(result) : json::serialize(result)) + '\n');
}
void emit_error(const json::object &error) {
    if (format(Stream::err) == Format::json) return write(Stream::err, json::serialize(error) + '\n');
    const auto *detail = error.if_contains("error");
    const auto &e = detail && detail->is_object() ? detail->as_object() : error;
    std::string text = colored(Stream::err) ? "\x1b[31m错误\x1b[0m：" : "错误：";
    text += text_of(e, "message").empty() ? json::serialize(error) : text_of(e, "message");
    std::string context = text_of(e, "reason");
    if (integer(e, "code")) context += (context.empty() ? "HTTP " : "，HTTP ") + text_of(e, "code");
    if (!context.empty()) text += "（" + context + "）";
    write(Stream::err, text + '\n');
}
} // namespace ais2api::console
