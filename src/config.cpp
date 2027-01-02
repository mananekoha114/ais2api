// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#include "ais2api/config.hpp"
#include "ais2api/logs.hpp"
#include "ais2api/tier_quota.hpp"
#include "ais2api/protocol.hpp"
#include "ais2api/runtime.hpp"
#include "ais2api/proxy.hpp"
#include <algorithm>
#include <cstdlib>
#include <limits>
#include <set>
#include <openssl/crypto.h>
#include <boost/asio/ip/address.hpp>
#include <cctype>

namespace ais2api {
namespace {
void merge(json::object &a, const json::object &b) {
  for (auto &v : b) {
    if (v.value().is_object() && a.if_contains(v.key()) &&
        a.at(v.key()).is_object())
      merge(a.at(v.key()).as_object(), v.value().as_object());
    else
      a[v.key()] = v.value();
  }
}
std::uint64_t number(const json::value &v) {
  if (v.is_uint64())
    return v.as_uint64();
  if (v.is_int64() && v.as_int64() >= 0)
    return static_cast<std::uint64_t>(v.as_int64());
  throw Error(400, "invalid_config", "Expected unsigned integer");
}
void fields(const json::object &o,
            std::initializer_list<std::string_view> allowed) {
  for (auto &p : o) {
    bool ok = false;
    for (auto k : allowed)
      if (p.key() == k)
        ok = true;
    if (!ok)
      throw Error(400, "invalid_config",
                  "Unknown configuration field: " + std::string(p.key()));
  }
}
bool env_exists(const char *key) {
#ifdef _WIN32
  std::wstring wide_key;
  while (*key)
    wide_key.push_back(static_cast<wchar_t>(*key++));
  return _wgetenv(wide_key.c_str()) != nullptr;
#else
  return std::getenv(key) != nullptr;
#endif
}
std::string path_text(const fs::path &path) {
  auto text = path.u8string();
  return {reinterpret_cast<const char *>(text.data()), text.size()};
}
std::string env(const char *k) {
#ifdef _WIN32
  std::wstring key;
  while (*k)
    key.push_back(static_cast<wchar_t>(*k++));
  auto value = _wgetenv(key.c_str());
  return value ? path_text(fs::path(value)) : "";
#else
  auto p = std::getenv(k);
  return p ? p : "";
#endif
}
std::string_view trimmed(std::string_view text) {
  const auto first = text.find_first_not_of(" \t\r\n");
  if (first == std::string_view::npos)
    return {};
  return text.substr(first, text.find_last_not_of(" \t\r\n") - first + 1);
}
bool json_object_text(std::string_view text) {
  return trimmed(text).starts_with('{');
}
// The reference project's MODEL_MAPPING form "alias:model,alias2:model2":
// each item splits at its last ':' and the first item for an alias wins.
json::object mapping_aliases(std::string_view text) {
  json::object aliases;
  while (!text.empty()) {
    const auto comma = text.find(',');
    const auto item = trimmed(text.substr(0, comma));
    text = comma == std::string_view::npos ? std::string_view{} : text.substr(comma + 1);
    if (item.empty())
      continue;
    const auto colon = item.rfind(':');
    const auto alias = colon == std::string_view::npos ? std::string_view{} : trimmed(item.substr(0, colon));
    const auto model = colon == std::string_view::npos ? std::string_view{} : trimmed(item.substr(colon + 1));
    if (alias.empty() || model.empty())
      throw Error(400, "invalid_config",
                  "AIS2API_MODEL_ALIASES must be a JSON object or alias:model items separated by commas");
    if (!aliases.if_contains(alias))
      aliases[alias] = model;
  }
  return aliases;
}
fs::path absolute_path(const fs::path &path, const fs::path &base) {
  return (path.is_absolute() ? path : base / path).lexically_normal();
}
std::string stored_path(const fs::path &path, const fs::path &config_file, bool portable) {
  if (!portable || path.empty() || config_file.empty())
    return path_text(path);
  auto relative = fs::absolute(path).lexically_normal().lexically_relative(
      fs::absolute(config_file).parent_path().lexically_normal());
  if (!relative.empty() && *relative.begin() != "..")
    return path_text(relative);
  return path_text(path);
}
void append_json(std::string &out, const json::value &value, std::size_t depth) {
  if (value.is_object()) {
    const auto &object = value.as_object();
    out += '{';
    std::size_t index = 0;
    for (const auto &entry : object) {
      out += '\n';
      out.append((depth + 1) * 2, ' ');
      out += json::serialize(json::value(entry.key()));
      out += ": ";
      append_json(out, entry.value(), depth + 1);
      if (++index < object.size())
        out += ',';
    }
    if (!object.empty()) {
      out += '\n';
      out.append(depth * 2, ' ');
    }
    out += '}';
  } else if (value.is_array()) {
    const auto &array = value.as_array();
    out += '[';
    for (std::size_t index = 0; index < array.size(); ++index) {
      out += '\n';
      out.append((depth + 1) * 2, ' ');
      append_json(out, array[index], depth + 1);
      if (index + 1 < array.size())
        out += ',';
    }
    if (!array.empty()) {
      out += '\n';
      out.append(depth * 2, ' ');
    }
    out += ']';
  } else {
    out += json::serialize(value);
  }
}
std::string formatted_config(const json::object &object) {
  std::string out;
  append_json(out, object, 0);
  out += '\n';
  return out;
}
} // namespace
fs::path Config::default_directory() {
  return executable_path().parent_path();
}
json::object Config::to_json(bool portable_paths) const {
  json::array proxy_pool_entries;
  proxy_pool_entries.reserve(proxy_pool.proxies.size());
  for (const auto &entry : proxy_pool.proxies) {
    proxy_pool_entries.push_back(json::object{
        {"id", entry.id},
        {"name", entry.name},
        {"url", entry.url},
        {"enabled", entry.enabled},
        {"relay", entry.relay ? json::value(*entry.relay) : json::value(nullptr)}});
  }
  return {{"version", version},
          {"bind", bind},
          {"port", port},
          {"api_key", api_key},
          {"admin_key", admin_key},
          {"admin_http_enabled", admin_http_enabled},
          {"admin_origins", admin_origins},
          {"api_origins", api_origins},
          {"cookie_import_key", cookie_import_key},
          {"cookie_import_max_accounts", cookie_import_max_accounts},
          {"cookie_import_timeout_seconds", cookie_import_timeout_seconds},
          {"data_dir", stored_path(data_dir, config_file, portable_paths)},
          {"browser_executable", stored_path(browser_executable, config_file, portable_paths)},
          {"default_account_backend", default_account_backend},
          {"proxy", proxy},
          {"browser_proxy_relay", browser_proxy_relay},
          {"headless", headless},
          {"ignore_unsupported_parameters", ignore_unsupported_parameters},
          {"search_model_drop_functions", search_model_drop_functions},
          {"expose_search_variants", expose_search_variants},
          {"default_safety_threshold", default_safety_threshold},
          {"backend_failover_seconds", backend_failover_seconds},
          {"continuation_retry_enabled", continuation_retry_enabled},
          {"browser_idle_seconds", browser_idle_seconds},
          {"nonstream_keepalive_seconds", nonstream_keepalive_seconds},
          {"request_retention_days", request_retention_days},
          {"limits",
           {{"request_bytes", limits.request_bytes},
            {"object_bytes", limits.object_bytes},
            {"relay_bytes", limits.relay_bytes},
            {"queue_size", limits.queue_size},
            {"queue_seconds", limits.queue_seconds},
            {"response_header_seconds", limits.response_header_seconds},
            {"generation_seconds", limits.generation_seconds},
            {"stream_idle_seconds", limits.stream_idle_seconds},
            {"max_attempts", limits.max_attempts},
            {"max_continuation_retries", limits.max_continuation_retries},
            {"max_connections", limits.max_connections},
            {"http_read_seconds", limits.http_read_seconds},
            {"admission_memory_bytes", limits.admission_memory_bytes},
            {"tool_registry_size", limits.tool_registry_size}}},
          {"cooldown",
           {{"enabled", cooldown.enabled},
            {"rate_limit_minute_seconds", cooldown.rate_limit_minute_seconds},
            {"rate_limit_model_seconds", cooldown.rate_limit_model_seconds},
            {"rate_limit_day_seconds", cooldown.rate_limit_day_seconds},
            {"daily_reset_cooldown_enabled", cooldown.daily_reset_cooldown_enabled},
            {"permission_seconds", cooldown.permission_seconds},
            {"auth_seconds", cooldown.auth_seconds},
            {"terms_seconds", cooldown.terms_seconds},
            {"respect_retry_after", cooldown.respect_retry_after},
            {"probe_interval_seconds", cooldown.probe_interval_seconds},
            {"congestion_window_seconds", cooldown.congestion_window_seconds}}},
          {"downloads",
           {{"github_mirror", downloads.github_mirror}}},
          {"catalogs",
           {{"pricing_url", catalogs.pricing_url},
            {"quota_url", catalogs.quota_url}}},
          {"proxy_pool",
           {{"enabled", proxy_pool.enabled},
            {"failover_policy", proxy_pool.failover_policy},
            {"health_check_interval_seconds", proxy_pool.health_check_interval_seconds},
            {"health_check_timeout_seconds", proxy_pool.health_check_timeout_seconds},
            {"health_check_url", proxy_pool.health_check_url},
            {"failure_threshold", proxy_pool.failure_threshold},
            {"recovery_seconds", proxy_pool.recovery_seconds},
            {"proxies", std::move(proxy_pool_entries)}}},
          {"logging",
           {{"level", logging.level},
            {"http_audit", logging.http_audit},
            {"rotate_mb", logging.rotate_mb},
            {"keep_files", logging.keep_files},
            {"mirror_to_service_log", logging.mirror_to_service_log}}},
          {"model_aliases", model_aliases},
          {"configured_models", configured_models},
          {"model_defaults", model_defaults},
          {"tier_quotas", tier_quotas}};
}
void Config::save() const {
  validate();
  atomic_write(config_file, formatted_config(to_json(true)), true);
}
static Config parse_config(Config c, json::object o);
Config Config::load(const fs::path &file, const json::object &overrides) {
  Config c;
  c.config_file = fs::absolute(file.empty() ? default_directory() / "config.json" : file).lexically_normal();
  c.data_dir = default_directory() / "data";
  // A brand-new installation starts with the well-known management password;
  // the service forces it to be replaced on first sign-in. Existing files keep
  // their stored value, including an empty key that disables management.
  if (!fs::exists(c.config_file)) {
    c.admin_key = std::string(default_admin_key);
  }
  auto o = c.to_json();
  std::optional<json::object> upgraded;
  std::string original;
  if (fs::exists(c.config_file)) {
    original = read_file(c.config_file);
    auto v = json::parse(original);
    if (!v.is_object())
      throw Error(400, "invalid_config", "Configuration must be an object");
    // Drop removed CDP options and migrate legacy browser_backend cleanly.
    // Map legacy "camoufox"/"cloakbrowser" to "auto" so existing Termux/Android
    // users remain on SpiderMonkey while desktops remain on Camoufox.
    auto &loaded = v.as_object();
    loaded.erase("browser_remote_allow_origins");
    loaded.erase("browser_site_isolation");
    if (auto backend = loaded.if_contains("browser_backend")) {
      if (!loaded.if_contains("default_account_backend")) {
        if (backend->is_string() &&
            (backend->as_string() == "camoufox" || backend->as_string() == "cloakbrowser"))
          loaded["default_account_backend"] = "auto";
        else
          loaded["default_account_backend"] = *backend;
      }
      loaded.erase("browser_backend");
    }
    // Fill missing fields recursively without changing stored paths or values.
    // Keep this separate from runtime settings so temporary overrides stay out
    // of the file, and browser auto-detection is repeated after relocation.
    upgraded = c.to_json(true);
    merge(*upgraded, loaded);
    // File paths belong to the configuration directory, regardless of the
    // shell's working directory or the detached service's startup location.
    for (auto key : {"data_dir", "browser_executable"})
      if (auto value = loaded.if_contains(key);
          value && value->is_string() && !value->as_string().empty())
        *value = path_text(absolute_path(fs::u8path(std::string(value->as_string())),
                                        c.config_file.parent_path()));
    merge(o, loaded);
    // Never rewrite an invalid file, even when an override could mask it.
    (void)parse_config(c, o);
  }
  json::object e;
  for (auto pair : {std::pair{"AIS2API_API_KEY", "api_key"},
                    {"AIS2API_ADMIN_KEY", "admin_key"},
                    {"AIS2API_COOKIE_IMPORT_KEY", "cookie_import_key"},
                    {"AIS2API_BIND", "bind"},
                    {"AIS2API_DATA_DIR", "data_dir"},
                    {"AIS2API_BROWSER_EXECUTABLE", "browser_executable"},
                    {"AIS2API_DEFAULT_ACCOUNT_BACKEND", "default_account_backend"},
                    {"AIS2API_PROXY", "proxy"},
                    {"AIS2API_DEFAULT_SAFETY_THRESHOLD", "default_safety_threshold"}}) {
    auto v = env(pair.first);
    if (env_exists(pair.first))
      e[pair.second] = v;
  }
  // Legacy alias: AIS2API_BROWSER_BACKEND applies only when
  // AIS2API_DEFAULT_ACCOUNT_BACKEND is unset ("cloakbrowser" maps to "auto").
  if (!e.if_contains("default_account_backend") && env_exists("AIS2API_BROWSER_BACKEND")) {
    auto v = env("AIS2API_BROWSER_BACKEND");
    e["default_account_backend"] = v == "cloakbrowser" ? std::string("auto") : std::move(v);
  }
  for (auto pair :
       {std::pair{"AIS2API_PORT", "port"},
        {"AIS2API_HEADLESS", "headless"},
        {"AIS2API_ADMIN_HTTP_ENABLED", "admin_http_enabled"},
        {"AIS2API_COOKIE_IMPORT_MAX_ACCOUNTS", "cookie_import_max_accounts"},
        {"AIS2API_COOKIE_IMPORT_TIMEOUT_SECONDS", "cookie_import_timeout_seconds"},
        {"AIS2API_BROWSER_PROXY_RELAY", "browser_proxy_relay"},
        {"AIS2API_IGNORE_UNSUPPORTED_PARAMETERS", "ignore_unsupported_parameters"},
        {"AIS2API_SEARCH_MODEL_DROP_FUNCTIONS", "search_model_drop_functions"},
        {"AIS2API_EXPOSE_SEARCH_VARIANTS", "expose_search_variants"},
        {"AIS2API_BACKEND_FAILOVER_SECONDS", "backend_failover_seconds"},
        {"AIS2API_CONTINUATION_RETRY_ENABLED", "continuation_retry_enabled"},
        {"AIS2API_BROWSER_IDLE_SECONDS", "browser_idle_seconds"},
        {"AIS2API_NONSTREAM_KEEPALIVE_SECONDS", "nonstream_keepalive_seconds"},
        {"AIS2API_REQUEST_RETENTION_DAYS", "request_retention_days"}}) {
    auto v = env(pair.first);
    if (env_exists(pair.first)) {
      try {
        e[pair.second] = json::parse(v);
      } catch (...) {
        throw Error(400, "invalid_config", "Invalid environment value");
      }
    }
  }
  for (auto pair : {std::pair{"AIS2API_ADMIN_ORIGINS", "admin_origins"},
                    {"AIS2API_API_ORIGINS", "api_origins"},
                    {"AIS2API_LIMITS", "limits"},
                    {"AIS2API_COOLDOWN", "cooldown"},
                    {"AIS2API_DOWNLOADS", "downloads"},
                    {"AIS2API_CATALOGS", "catalogs"},
                    {"AIS2API_LOGGING", "logging"},
                    {"AIS2API_MODEL_ALIASES", "model_aliases"},
                    {"AIS2API_CONFIGURED_MODELS", "configured_models"},
                    {"AIS2API_MODEL_DEFAULTS", "model_defaults"},
                    {"AIS2API_TIER_QUOTAS", "tier_quotas"}}) {
    auto value = env(pair.first);
    if (env_exists(pair.first)) {
      if (std::string_view(pair.second) == "model_aliases" && !json_object_text(value)) {
        e[pair.second] = mapping_aliases(value);
        continue;
      }
      try {
        e[pair.second] = json::parse(value);
      } catch (...) {
        throw Error(400, "invalid_config", "Invalid JSON environment value");
      }
    }
  }
  json::object limit_env;
  for (auto pair : {std::pair{"AIS2API_REQUEST_BYTES", "request_bytes"},
                    {"AIS2API_OBJECT_BYTES", "object_bytes"},
                    {"AIS2API_RELAY_BYTES", "relay_bytes"},
                    {"AIS2API_QUEUE_SIZE", "queue_size"},
                    {"AIS2API_QUEUE_SECONDS", "queue_seconds"},
                    {"AIS2API_RESPONSE_HEADER_SECONDS", "response_header_seconds"},
                    {"AIS2API_GENERATION_SECONDS", "generation_seconds"},
                    {"AIS2API_STREAM_IDLE_SECONDS", "stream_idle_seconds"},
                    {"AIS2API_MAX_ATTEMPTS", "max_attempts"},
                    {"AIS2API_MAX_CONTINUATION_RETRIES", "max_continuation_retries"},
                    {"AIS2API_MAX_CONNECTIONS", "max_connections"},
                    {"AIS2API_HTTP_READ_SECONDS", "http_read_seconds"},
                    {"AIS2API_ADMISSION_MEMORY_BYTES", "admission_memory_bytes"},
                    {"AIS2API_TOOL_REGISTRY_SIZE", "tool_registry_size"}}) {
    auto value = env(pair.first);
    if (env_exists(pair.first)) {
      try {
        limit_env[pair.second] = json::parse(value);
      } catch (...) {
        throw Error(400, "invalid_config", "Invalid numeric environment value");
      }
    }
  }
  if (!limit_env.empty()) {
    if (!e.if_contains("limits"))
      e["limits"] = json::object{};
    if (!e.at("limits").is_object())
      throw Error(400, "invalid_config", "AIS2API_LIMITS must be an object");
    merge(e.at("limits").as_object(), limit_env);
  }
  json::object cooldown_env;
  for (auto pair : {std::pair{"AIS2API_COOLDOWN_ENABLED", "enabled"},
                    {"AIS2API_COOLDOWN_MINUTE_SECONDS", "rate_limit_minute_seconds"},
                    {"AIS2API_COOLDOWN_MODEL_SECONDS", "rate_limit_model_seconds"},
                    {"AIS2API_COOLDOWN_DAY_SECONDS", "rate_limit_day_seconds"},
                    {"AIS2API_COOLDOWN_DAILY_RESET_ENABLED", "daily_reset_cooldown_enabled"},
                    {"AIS2API_COOLDOWN_PERMISSION_SECONDS", "permission_seconds"},
                    {"AIS2API_COOLDOWN_AUTH_SECONDS", "auth_seconds"},
                    {"AIS2API_COOLDOWN_TERMS_SECONDS", "terms_seconds"},
                    {"AIS2API_COOLDOWN_RESPECT_RETRY_AFTER", "respect_retry_after"},
                    {"AIS2API_COOLDOWN_PROBE_INTERVAL_SECONDS", "probe_interval_seconds"},
                    {"AIS2API_COOLDOWN_CONGESTION_WINDOW_SECONDS", "congestion_window_seconds"}}) {
    auto value = env(pair.first);
    if (env_exists(pair.first)) {
      try {
        cooldown_env[pair.second] = json::parse(value);
      } catch (...) {
        throw Error(400, "invalid_config", "Invalid cooldown environment value");
      }
    }
  }
  if (!cooldown_env.empty()) {
    if (!e.if_contains("cooldown"))
      e["cooldown"] = json::object{};
    if (!e.at("cooldown").is_object())
      throw Error(400, "invalid_config", "AIS2API_COOLDOWN must be an object");
    merge(e.at("cooldown").as_object(), cooldown_env);
  }
  if (env_exists("AIS2API_GITHUB_MIRROR")) {
    if (!e.if_contains("downloads"))
      e["downloads"] = json::object{};
    if (!e.at("downloads").is_object())
      throw Error(400, "invalid_config", "AIS2API_DOWNLOADS must be an object");
    e.at("downloads").as_object()["github_mirror"] = env("AIS2API_GITHUB_MIRROR");
  }
  json::object catalogs_env;
  for (auto pair : {std::pair{"AIS2API_PRICING_URL", "pricing_url"},
                    {"AIS2API_QUOTA_URL", "quota_url"}}) {
    if (env_exists(pair.first))
      catalogs_env[pair.second] = env(pair.first);
  }
  if (!catalogs_env.empty()) {
    if (!e.if_contains("catalogs"))
      e["catalogs"] = json::object{};
    if (!e.at("catalogs").is_object())
      throw Error(400, "invalid_config", "AIS2API_CATALOGS must be an object");
    merge(e.at("catalogs").as_object(), catalogs_env);
  }
  json::object proxy_pool_env;
  for (auto pair : {std::pair{"AIS2API_PROXY_POOL_ENABLED", "enabled"},
                    {"AIS2API_PROXY_POOL_HEALTH_CHECK_INTERVAL_SECONDS", "health_check_interval_seconds"},
                    {"AIS2API_PROXY_POOL_HEALTH_CHECK_TIMEOUT_SECONDS", "health_check_timeout_seconds"},
                    {"AIS2API_PROXY_POOL_FAILURE_THRESHOLD", "failure_threshold"},
                    {"AIS2API_PROXY_POOL_RECOVERY_SECONDS", "recovery_seconds"}}) {
    auto value = env(pair.first);
    if (env_exists(pair.first)) {
      try {
        proxy_pool_env[pair.second] = json::parse(value);
      } catch (...) {
        throw Error(400, "invalid_config", "Invalid proxy_pool environment value");
      }
    }
  }
  for (auto pair : {std::pair{"AIS2API_PROXY_POOL_FAILOVER_POLICY", "failover_policy"},
                    {"AIS2API_PROXY_POOL_HEALTH_CHECK_URL", "health_check_url"}}) {
    if (env_exists(pair.first))
      proxy_pool_env[pair.second] = env(pair.first);
  }
  if (!proxy_pool_env.empty()) {
    if (!e.if_contains("proxy_pool"))
      e["proxy_pool"] = json::object{};
    if (!e.at("proxy_pool").is_object())
      throw Error(400, "invalid_config", "proxy_pool must be an object");
    merge(e.at("proxy_pool").as_object(), proxy_pool_env);
  }
  json::object logging_env;
  for (auto pair : {std::pair{"AIS2API_LOG_LEVEL", "level"},
                    {"AIS2API_LOG_HTTP_AUDIT", "http_audit"}}) {
    if (env_exists(pair.first)) {
      auto value = env(pair.first);
      for (char &ch : value)
        ch = static_cast<char>(std::tolower(static_cast<unsigned char>(ch)));
      logging_env[pair.second] = std::move(value);
    }
  }
  for (auto pair : {std::pair{"AIS2API_LOG_ROTATE_MB", "rotate_mb"},
                    {"AIS2API_LOG_KEEP_FILES", "keep_files"},
                    {"AIS2API_LOG_MIRROR_TO_SERVICE_LOG", "mirror_to_service_log"}}) {
    auto value = env(pair.first);
    if (env_exists(pair.first)) {
      try {
        logging_env[pair.second] = json::parse(value);
      } catch (...) {
        throw Error(400, "invalid_config", "Invalid logging environment value");
      }
    }
  }
  if (!logging_env.empty()) {
    if (!e.if_contains("logging"))
      e["logging"] = json::object{};
    if (!e.at("logging").is_object())
      throw Error(400, "invalid_config", "AIS2API_LOGGING must be an object");
    merge(e.at("logging").as_object(), logging_env);
  }
  merge(o, e);
  merge(o, overrides);
  auto result = parse_config(std::move(c), std::move(o));
  if (upgraded) {
    const auto formatted = formatted_config(*upgraded);
    if (formatted != original)
      atomic_write(result.config_file, formatted, true);
  }
  return result;
}
static Config parse_config(Config c, json::object o) {
  fields(o, {"version", "bind", "port", "api_key", "admin_key", "admin_http_enabled", "admin_origins",
             "api_origins", "cookie_import_key", "cookie_import_max_accounts",
             "cookie_import_timeout_seconds", "data_dir", "browser_executable",
             "default_account_backend", "proxy", "browser_proxy_relay", "headless",
             "ignore_unsupported_parameters", "search_model_drop_functions",
             "expose_search_variants", "default_safety_threshold", "backend_failover_seconds",
             "browser_idle_seconds", "limits", "cooldown", "downloads", "catalogs", "proxy_pool",
             "logging", "model_aliases", "configured_models", "model_defaults", "tier_quotas",
             "request_retention_days", "continuation_retry_enabled", "nonstream_keepalive_seconds"});
  auto text = [&](const char *k) {
    if (!o.at(k).is_string())
      throw Error(400, "invalid_config", "Expected string: " + std::string(k));
    return std::string(o.at(k).as_string());
  };
  if (number(o.at("version")) != 1)
    throw Error(400, "invalid_config", "Unsupported configuration version");
  auto port = number(o.at("port"));
  if (port == 0 || port > 65535)
    throw Error(400, "invalid_config", "Port outside 1..65535");
  c.port = static_cast<unsigned short>(port);
  c.bind = text("bind");
  c.api_key = text("api_key");
  c.admin_key = text("admin_key");
  if (!o.at("admin_http_enabled").is_bool())
    throw Error(400, "invalid_config", "admin_http_enabled must be boolean");
  c.admin_http_enabled = o.at("admin_http_enabled").as_bool();
  if (!o.at("admin_origins").is_array())
    throw Error(400, "invalid_config", "admin_origins must be an array");
  c.admin_origins = o.at("admin_origins").as_array();
  if (!o.at("api_origins").is_array())
    throw Error(400, "invalid_config", "api_origins must be an array");
  c.api_origins = o.at("api_origins").as_array();
  c.cookie_import_key = text("cookie_import_key");
  auto import_accounts = number(o.at("cookie_import_max_accounts"));
  auto import_timeout = number(o.at("cookie_import_timeout_seconds"));
  if (import_accounts < 1 || import_accounts > 32 || import_timeout < 1 || import_timeout > 240)
    throw Error(400, "invalid_config", "Cookie import permits 1..32 accounts and a 1..240 second timeout");
  c.cookie_import_max_accounts = static_cast<unsigned>(import_accounts);
  c.cookie_import_timeout_seconds = static_cast<unsigned>(import_timeout);
  c.data_dir = fs::u8path(text("data_dir"));
  c.browser_executable = fs::u8path(text("browser_executable"));
  // Explicit CLI/environment relative paths retain their normal shell meaning.
  if (!c.data_dir.empty())
    c.data_dir = fs::absolute(c.data_dir).lexically_normal();
  if (!c.browser_executable.empty())
    c.browser_executable = fs::absolute(c.browser_executable).lexically_normal();
  c.default_account_backend = text("default_account_backend");
  c.proxy = text("proxy");
  if (!o.at("browser_proxy_relay").is_bool())
    throw Error(400, "invalid_config", "browser_proxy_relay must be boolean");
  c.browser_proxy_relay = o.at("browser_proxy_relay").as_bool();
  if (!o.at("headless").is_bool())
    throw Error(400, "invalid_config", "headless must be boolean");
  c.headless = o.at("headless").as_bool();
  if (!o.at("ignore_unsupported_parameters").is_bool())
    throw Error(400, "invalid_config", "ignore_unsupported_parameters must be boolean");
  c.ignore_unsupported_parameters = o.at("ignore_unsupported_parameters").as_bool();
  if (!o.at("search_model_drop_functions").is_bool())
    throw Error(400, "invalid_config", "search_model_drop_functions must be boolean");
  c.search_model_drop_functions = o.at("search_model_drop_functions").as_bool();
  if (!o.at("expose_search_variants").is_bool())
    throw Error(400, "invalid_config", "expose_search_variants must be boolean");
  c.expose_search_variants = o.at("expose_search_variants").as_bool();
  c.default_safety_threshold = text("default_safety_threshold");
  const auto failover = number(o.at("backend_failover_seconds"));
  if (failover > 604800)
    throw Error(400, "invalid_config", "backend_failover_seconds must be 0..604800");
  c.backend_failover_seconds = static_cast<unsigned>(failover);
  if (!o.at("continuation_retry_enabled").is_bool())
    throw Error(400, "invalid_config", "continuation_retry_enabled must be boolean");
  c.continuation_retry_enabled = o.at("continuation_retry_enabled").as_bool();
  const auto idle = number(o.at("browser_idle_seconds"));
  if (idle > 86400)
    throw Error(400, "invalid_config", "browser_idle_seconds must be 0 or 10..86400");
  c.browser_idle_seconds = static_cast<unsigned>(idle);
  const auto keepalive = number(o.at("nonstream_keepalive_seconds"));
  if (keepalive > 120)
    throw Error(400, "invalid_config", "nonstream_keepalive_seconds must be 0..120");
  c.nonstream_keepalive_seconds = static_cast<unsigned>(keepalive);
  const auto retention = number(o.at("request_retention_days"));
  if (retention < 1 || retention > 3650)
    throw Error(400, "invalid_config", "request_retention_days must be 1..3650");
  c.request_retention_days = static_cast<unsigned>(retention);
  if (!o.at("limits").is_object() || !o.at("cooldown").is_object() ||
      !o.at("downloads").is_object() || !o.at("catalogs").is_object() ||
      !o.at("proxy_pool").is_object() || !o.at("logging").is_object() ||
      !o.at("model_aliases").is_object() ||
      !o.at("configured_models").is_array() || !o.at("model_defaults").is_object() ||
      !o.at("tier_quotas").is_object())
    throw Error(400, "invalid_config", "Invalid configuration container");
  auto &l = o.at("limits").as_object();
  fields(l, {"request_bytes", "object_bytes", "relay_bytes", "queue_size",
             "queue_seconds", "response_header_seconds", "generation_seconds",
             "stream_idle_seconds", "max_attempts", "max_continuation_retries",
             "max_connections", "http_read_seconds", "admission_memory_bytes",
             "tool_registry_size"});
  auto n = [&](const char *k) {
    auto x = number(l.at(k));
    if (!x || x > std::numeric_limits<unsigned>::max())
      throw Error(400, "invalid_config", "Limit outside supported range");
    return static_cast<unsigned>(x);
  };
  c.limits.request_bytes = n("request_bytes");
  c.limits.object_bytes = n("object_bytes");
  c.limits.relay_bytes = n("relay_bytes");
  c.limits.queue_size = n("queue_size");
  c.limits.queue_seconds = n("queue_seconds");
  c.limits.response_header_seconds = n("response_header_seconds");
  c.limits.generation_seconds = n("generation_seconds");
  c.limits.stream_idle_seconds = n("stream_idle_seconds");
  c.limits.max_attempts = n("max_attempts");
  const auto cont_retries = number(l.at("max_continuation_retries"));
  if (cont_retries > 16)
    throw Error(400, "invalid_config", "max_continuation_retries must be 0..16");
  c.limits.max_continuation_retries = static_cast<unsigned>(cont_retries);
  c.limits.max_connections = n("max_connections");
  c.limits.http_read_seconds = n("http_read_seconds");
  const auto admission_mem = number(l.at("admission_memory_bytes"));
  if (admission_mem < 1048576 || admission_mem > 4294967295ull)
    throw Error(400, "invalid_config", "limits.admission_memory_bytes must be 1048576..4294967295");
  c.limits.admission_memory_bytes = static_cast<std::size_t>(admission_mem);
  c.limits.tool_registry_size = n("tool_registry_size");
  auto &cd = o.at("cooldown").as_object();
  fields(cd, {"enabled", "rate_limit_minute_seconds", "rate_limit_model_seconds",
              "rate_limit_day_seconds", "daily_reset_cooldown_enabled",
              "permission_seconds", "auth_seconds", "terms_seconds",
              "respect_retry_after", "probe_interval_seconds",
              "congestion_window_seconds"});
  auto cd_bool = [&](const char *k) {
    if (!cd.at(k).is_bool())
      throw Error(400, "invalid_config", std::string("cooldown.") + k + " must be boolean");
    return cd.at(k).as_bool();
  };
  auto cd_uint = [&](const char *k, unsigned max_value) {
    auto x = number(cd.at(k));
    if (x > max_value)
      throw Error(400, "invalid_config",
                  std::string("cooldown.") + k + " must be 0.." + std::to_string(max_value));
    return static_cast<unsigned>(x);
  };
  c.cooldown.enabled = cd_bool("enabled");
  c.cooldown.rate_limit_minute_seconds = cd_uint("rate_limit_minute_seconds", 86400);
  c.cooldown.rate_limit_model_seconds = cd_uint("rate_limit_model_seconds", 86400);
  c.cooldown.rate_limit_day_seconds = cd_uint("rate_limit_day_seconds", 86400);
  c.cooldown.daily_reset_cooldown_enabled = cd_bool("daily_reset_cooldown_enabled");
  c.cooldown.permission_seconds = cd_uint("permission_seconds", 86400);
  c.cooldown.auth_seconds = cd_uint("auth_seconds", 86400);
  c.cooldown.terms_seconds = cd_uint("terms_seconds", 86400);
  c.cooldown.respect_retry_after = cd_bool("respect_retry_after");
  c.cooldown.probe_interval_seconds = cd_uint("probe_interval_seconds", 3600);
  c.cooldown.congestion_window_seconds = cd_uint("congestion_window_seconds", 300);
  auto &dl = o.at("downloads").as_object();
  fields(dl, {"github_mirror"});
  if (!dl.at("github_mirror").is_string())
    throw Error(400, "invalid_config", "downloads.github_mirror must be a string");
  c.downloads.github_mirror = std::string(dl.at("github_mirror").as_string());
  auto &cat = o.at("catalogs").as_object();
  fields(cat, {"pricing_url", "quota_url"});
  if (!cat.at("pricing_url").is_string())
    throw Error(400, "invalid_config", "catalogs.pricing_url must be a string");
  if (!cat.at("quota_url").is_string())
    throw Error(400, "invalid_config", "catalogs.quota_url must be a string");
  c.catalogs.pricing_url = std::string(cat.at("pricing_url").as_string());
  c.catalogs.quota_url = std::string(cat.at("quota_url").as_string());
  auto &pp = o.at("proxy_pool").as_object();
  fields(pp, {"enabled", "failover_policy", "health_check_interval_seconds",
              "health_check_timeout_seconds", "health_check_url",
              "failure_threshold", "recovery_seconds", "proxies"});
  if (!pp.at("enabled").is_bool())
    throw Error(400, "invalid_config", "proxy_pool.enabled must be boolean");
  c.proxy_pool.enabled = pp.at("enabled").as_bool();
  if (!pp.at("failover_policy").is_string())
    throw Error(400, "invalid_config", "proxy_pool.failover_policy must be a string");
  c.proxy_pool.failover_policy = std::string(pp.at("failover_policy").as_string());
  const auto hc_interval = number(pp.at("health_check_interval_seconds"));
  if (hc_interval && (hc_interval < 30 || hc_interval > 86400))
    throw Error(400, "invalid_config", "proxy_pool.health_check_interval_seconds must be 0 or 30..86400");
  c.proxy_pool.health_check_interval_seconds = static_cast<unsigned>(hc_interval);
  const auto hc_timeout = number(pp.at("health_check_timeout_seconds"));
  if (hc_timeout < 1 || hc_timeout > 60)
    throw Error(400, "invalid_config", "proxy_pool.health_check_timeout_seconds must be 1..60");
  c.proxy_pool.health_check_timeout_seconds = static_cast<unsigned>(hc_timeout);
  if (!pp.at("health_check_url").is_string())
    throw Error(400, "invalid_config", "proxy_pool.health_check_url must be a string");
  c.proxy_pool.health_check_url = std::string(pp.at("health_check_url").as_string());
  const auto fail_threshold = number(pp.at("failure_threshold"));
  if (fail_threshold < 1 || fail_threshold > 20)
    throw Error(400, "invalid_config", "proxy_pool.failure_threshold must be 1..20");
  c.proxy_pool.failure_threshold = static_cast<unsigned>(fail_threshold);
  const auto recovery = number(pp.at("recovery_seconds"));
  if (recovery < 10 || recovery > 86400)
    throw Error(400, "invalid_config", "proxy_pool.recovery_seconds must be 10..86400");
  c.proxy_pool.recovery_seconds = static_cast<unsigned>(recovery);
  if (!pp.at("proxies").is_array())
    throw Error(400, "invalid_config", "proxy_pool.proxies must be an array");
  const auto &pp_proxies = pp.at("proxies").as_array();
  if (pp_proxies.size() > 64)
    throw Error(400, "invalid_config", "proxy_pool.proxies permits at most 64 entries");
  c.proxy_pool.proxies.clear();
  c.proxy_pool.proxies.reserve(pp_proxies.size());
  for (const auto &item : pp_proxies) {
    if (!item.is_object())
      throw Error(400, "invalid_config", "proxy_pool.proxies entries must be objects");
    const auto &entry_obj = item.as_object();
    fields(entry_obj, {"id", "name", "url", "enabled", "relay"});
    ProxyPoolEntry entry;
    const auto *id_val = entry_obj.if_contains("id");
    if (!id_val || !id_val->is_string())
      throw Error(400, "invalid_config", "proxy_pool.proxies entry requires string id");
    entry.id = std::string(id_val->as_string());
    if (const auto *name_val = entry_obj.if_contains("name")) {
      if (!name_val->is_string())
        throw Error(400, "invalid_config", "proxy_pool.proxies entry name must be a string");
      entry.name = std::string(name_val->as_string());
    }
    const auto *url_val = entry_obj.if_contains("url");
    if (!url_val || !url_val->is_string())
      throw Error(400, "invalid_config", "proxy_pool.proxies entry requires string url");
    entry.url = std::string(url_val->as_string());
    if (const auto *enabled_val = entry_obj.if_contains("enabled")) {
      if (!enabled_val->is_bool())
        throw Error(400, "invalid_config", "proxy_pool.proxies entry enabled must be boolean");
      entry.enabled = enabled_val->as_bool();
    }
    if (const auto *relay_val = entry_obj.if_contains("relay"); relay_val && !relay_val->is_null()) {
      if (!relay_val->is_bool())
        throw Error(400, "invalid_config", "proxy_pool.proxies entry relay must be boolean or null");
      entry.relay = relay_val->as_bool();
    }
    c.proxy_pool.proxies.push_back(std::move(entry));
  }
  auto &lg = o.at("logging").as_object();
  fields(lg, {"level", "http_audit", "rotate_mb", "keep_files", "mirror_to_service_log"});
  if (!lg.at("level").is_string())
    throw Error(400, "invalid_config", "logging.level must be a string");
  c.logging.level = std::string(lg.at("level").as_string());
  if (!lg.at("http_audit").is_string())
    throw Error(400, "invalid_config", "logging.http_audit must be a string");
  c.logging.http_audit = std::string(lg.at("http_audit").as_string());
  const auto rotate_mb = number(lg.at("rotate_mb"));
  if (rotate_mb < 1 || rotate_mb > 128)
    throw Error(400, "invalid_config", "logging.rotate_mb must be 1..128");
  c.logging.rotate_mb = static_cast<unsigned>(rotate_mb);
  const auto keep_files = number(lg.at("keep_files"));
  if (keep_files < logs::Journal::min_keep_files || keep_files > logs::Journal::max_keep_files)
    throw Error(400, "invalid_config", "logging.keep_files must be 1..10");
  c.logging.keep_files = static_cast<unsigned>(keep_files);
  if (!lg.at("mirror_to_service_log").is_bool())
    throw Error(400, "invalid_config", "logging.mirror_to_service_log must be boolean");
  c.logging.mirror_to_service_log = lg.at("mirror_to_service_log").as_bool();
  c.model_aliases = o.at("model_aliases").as_object();
  c.configured_models = o.at("configured_models").as_array();
  c.model_defaults = o.at("model_defaults").as_object();
  c.tier_quotas = o.at("tier_quotas").as_object();
  c.validate();
  return c;
}

static bool has_redacted_proxy_credentials(std::string_view proxy) {
  while (!proxy.empty() && std::isspace(static_cast<unsigned char>(proxy.front()))) proxy.remove_prefix(1);
  while (!proxy.empty() && std::isspace(static_cast<unsigned char>(proxy.back()))) proxy.remove_suffix(1);
  auto begin = proxy.find("://");
  begin = begin == std::string_view::npos ? 0 : begin + 3;
  auto end = proxy.find_first_of("/?#", begin);
  auto authority = proxy.substr(begin, end == std::string_view::npos ? std::string_view::npos : end - begin);
  auto at = authority.rfind('@');
  return at != std::string_view::npos && authority.substr(0, at) == "***";
}

Config Config::patched(const json::object& patch) const {
  auto o = to_json();
  for (const auto& entry : patch) {
    if ((entry.key() == "limits" || entry.key() == "cooldown" ||
         entry.key() == "downloads" || entry.key() == "catalogs" ||
         entry.key() == "proxy_pool" || entry.key() == "logging") &&
        entry.value().is_object())
      merge(o.at(entry.key()).as_object(), entry.value().as_object());
    else
      o[entry.key()] = entry.value();
  }
  for (auto key : {"api_key", "admin_key", "cookie_import_key"})
    if (auto value = patch.if_contains(key); value && value->is_string() && value->as_string() == "***")
      throw Error(400, "invalid_config", "Redacted secrets cannot be saved");
  if (auto value = patch.if_contains("proxy"); value && value->is_string() &&
      has_redacted_proxy_credentials(std::string_view(value->as_string().data(), value->as_string().size())))
    throw Error(400, "invalid_config", "Redacted proxy credentials cannot be saved");
  if (auto *pp_patch = patch.if_contains("proxy_pool"); pp_patch && pp_patch->is_object()) {
    if (auto *proxies_patch = pp_patch->as_object().if_contains("proxies");
        proxies_patch && proxies_patch->is_array()) {
      auto &merged_proxies = o.at("proxy_pool").as_object().at("proxies").as_array();
      for (auto &item : merged_proxies) {
        if (!item.is_object()) continue;
        auto &obj = item.as_object();
        auto *url_val = obj.if_contains("url");
        if (!url_val || !url_val->is_string()) continue;
        std::string_view raw_url(url_val->as_string().data(), url_val->as_string().size());
        if (!has_redacted_proxy_credentials(raw_url)) continue;
        while (!raw_url.empty() && std::isspace(static_cast<unsigned char>(raw_url.front())))
          raw_url.remove_prefix(1);
        while (!raw_url.empty() && std::isspace(static_cast<unsigned char>(raw_url.back())))
          raw_url.remove_suffix(1);
        const auto *id_val = obj.if_contains("id");
        bool preserved = false;
        if (id_val && id_val->is_string()) {
          const std::string_view entry_id(id_val->as_string().data(), id_val->as_string().size());
          for (const auto &existing : proxy_pool.proxies) {
            if (existing.id == entry_id && !has_redacted_proxy_credentials(existing.url) &&
                redact_proxy_url(existing.url) == raw_url) {
              *url_val = existing.url;
              preserved = true;
              break;
            }
          }
        }
        if (!preserved)
          throw Error(400, "invalid_config", "Redacted proxy credentials cannot be saved");
      }
    }
  }
  if (auto value = patch.if_contains("admin_key"); value && value->is_string() && !value->as_string().empty()) {
    const std::string_view next(value->as_string().data(), value->as_string().size());
    validate_admin_password(next, {});
  }
  // Only limits, cooldown, downloads, catalogs, proxy_pool, and logging merge recursively. Model maps and arrays replace the old value.
  return parse_config(*this, std::move(o));
}
bool restart_required(const Config& previous, const Config& next) {
  return next.bind != previous.bind || next.port != previous.port ||
    next.data_dir != previous.data_dir || next.browser_executable != previous.browser_executable ||
    next.proxy != previous.proxy || next.browser_proxy_relay != previous.browser_proxy_relay ||
    next.headless != previous.headless;
}
static bool valid_admin_origin(std::string_view origin) {
  auto start = origin.starts_with("https://") ? 8u : origin.starts_with("http://") ? 7u : 0u;
  if (!start) return false;
  auto authority = origin.substr(start);
  if (authority.empty() || authority.find_first_of("/?#@*\\") != std::string_view::npos) return false;
  for (unsigned char ch : authority) if (ch <= 32 || ch >= 127) return false;
  std::string_view host, port;
  if (authority.front() == '[') {
    auto end = authority.find(']');
    if (end == std::string_view::npos) return false;
    host = authority.substr(1, end - 1);
    boost::system::error_code ec;
    auto address = boost::asio::ip::make_address(std::string(host), ec);
    if (ec || !address.is_v6() || host.find('%') != std::string_view::npos) return false;
    auto rest = authority.substr(end + 1);
    if (!rest.empty()) { if (rest.front() != ':') return false; port = rest.substr(1); if (port.empty()) return false; }
  } else {
    auto colon = authority.find(':');
    host = authority.substr(0, colon);
    if (colon != std::string_view::npos) { port = authority.substr(colon + 1); if (port.empty()) return false; }
    if (host.empty() || host.size() > 253) return false;
    if (host.back() == '.') host.remove_suffix(1);
    if (host.empty()) return false;
    while (!host.empty()) {
      auto dot = host.find('.'); auto label = host.substr(0, dot);
      if (label.empty() || label.size() > 63 || label.front() == '-' || label.back() == '-') return false;
      for (unsigned char ch : label) if (!std::isalnum(ch) && ch != '-') return false;
      if (dot == std::string_view::npos) break;
      host.remove_prefix(dot + 1);
    }
  }
  if (!port.empty()) {
    unsigned value = 0;
    for (unsigned char ch : port) { if (ch < '0' || ch > '9') return false; value = value * 10 + ch - '0'; if (value > 65535) return false; }
    if (!value) return false;
  }
  return true;
}

static bool valid_safety_threshold(std::string_view threshold) {
  return threshold == "OFF" || threshold == "BLOCK_NONE" || threshold == "BLOCK_ONLY_HIGH" ||
         threshold == "BLOCK_MEDIUM_AND_ABOVE" || threshold == "BLOCK_LOW_AND_ABOVE" ||
         threshold == "UNSET";
}

void Config::validate() const {
  if (admin_key == "***" || api_key == "***" || cookie_import_key == "***")
    throw Error(400, "invalid_config", "Redacted secrets cannot be saved");
  if (has_redacted_proxy_credentials(proxy))
    throw Error(400, "invalid_config", "Redacted proxy credentials cannot be saved");
  if (admin_key.size() > 4096 || std::any_of(admin_key.begin(), admin_key.end(), [](unsigned char ch) { return ch < 33 || ch > 126; }))
    throw Error(400, "invalid_config", "admin_key must be empty or visible ASCII without whitespace");
  for (const auto& origin : admin_origins)
    if (!origin.is_string() || !valid_admin_origin(std::string_view(origin.as_string().data(), origin.as_string().size())))
      throw Error(400, "invalid_config", "admin_origins must contain exact HTTP(S) origins");
  for (const auto& origin : api_origins) {
    if (!origin.is_string())
      throw Error(400, "invalid_config", "api_origins must contain \"*\" or exact HTTP(S) origins");
    const std::string_view text(origin.as_string().data(), origin.as_string().size());
    if (text != "*" && !valid_admin_origin(text))
      throw Error(400, "invalid_config", "api_origins must contain \"*\" or exact HTTP(S) origins");
  }
  if (default_account_backend != "auto" && default_account_backend != "camoufox" &&
      default_account_backend != "spidermonkey")
    throw Error(400, "invalid_config", "default_account_backend must be auto, camoufox or spidermonkey");
  if (!valid_safety_threshold(default_safety_threshold))
    throw Error(400, "invalid_config",
                "default_safety_threshold must be OFF, BLOCK_NONE, BLOCK_ONLY_HIGH, BLOCK_MEDIUM_AND_ABOVE, BLOCK_LOW_AND_ABOVE or UNSET");
  if (backend_failover_seconds > 604800)
    throw Error(400, "invalid_config", "backend_failover_seconds must be 0..604800");
  if (!downloads.github_mirror.empty() && !valid_remote_url(downloads.github_mirror, false))
    throw Error(400, "invalid_config",
                "downloads.github_mirror must be empty, an HTTPS URL, or a private/loopback HTTP URL without credentials, query or fragment");
  if (!catalogs.pricing_url.empty() && !valid_remote_url(catalogs.pricing_url, true))
    throw Error(400, "invalid_config",
                "catalogs.pricing_url must be empty, an HTTPS URL, or a private/loopback HTTP URL without credentials or fragment");
  if (!catalogs.quota_url.empty() && !valid_remote_url(catalogs.quota_url, true))
    throw Error(400, "invalid_config",
                "catalogs.quota_url must be empty, an HTTPS URL, or a private/loopback HTTP URL without credentials or fragment");
  if (bind.empty() || data_dir.empty() || !port)
    throw Error(400, "invalid_config",
                "Bind, data directory and port are required");
  if (api_key.size() > 4096 ||
      std::any_of(api_key.begin(), api_key.end(), [](unsigned char ch) {
        return ch < 33 || ch > 126;
      }))
    throw Error(400, "invalid_config",
                "api_key must be empty or at most 4096 visible ASCII characters without whitespace");
  if (cookie_import_key.size() > 4096 ||
      std::any_of(cookie_import_key.begin(), cookie_import_key.end(), [](unsigned char ch) {
        return ch < 33 || ch > 126;
      }))
    throw Error(400, "invalid_config", "cookie_import_key must be empty or at most 4096 visible ASCII characters without whitespace");
  // Only the relay needs a single parseable proxy URL; the direct path keeps
  // passing other forms through unchanged.
  if (browser_proxy_relay && !proxy.empty()) {
    const auto endpoint = parse_proxy(proxy);
    if (!endpoint || !relay_supports(*endpoint))
      throw Error(400, "invalid_config", "browser_proxy_relay needs proxy as http://[user:password@]host:port or socks5://[user:password@]host:port");
  }
  if (browser_idle_seconds && (browser_idle_seconds < 10 || browser_idle_seconds > 86400))
    throw Error(400, "invalid_config", "browser_idle_seconds must be 0 or 10..86400");
  if (nonstream_keepalive_seconds > 120)
    throw Error(400, "invalid_config", "nonstream_keepalive_seconds must be 0..120");
  if (request_retention_days < 1 || request_retention_days > 3650)
    throw Error(400, "invalid_config", "request_retention_days must be 1..3650");
  if (!cookie_import_max_accounts || cookie_import_max_accounts > 32 ||
      !cookie_import_timeout_seconds || cookie_import_timeout_seconds > 240)
    throw Error(400, "invalid_config", "Cookie import permits 1..32 accounts and a 1..240 second timeout");
  for (auto &p : model_aliases) {
    if (!p.value().is_string() || p.value().as_string().empty())
      throw Error(400, "invalid_config",
                  "Model aliases must map to nonempty strings");
    try {
      validate_model_target(p.value().as_string());
    } catch (const Error &error) {
      throw Error(400, "invalid_config",
                  "Model alias \"" + std::string(p.key()) + "\": " + error.what());
    }
  }
  for (auto &m : configured_models)
    if (!m.is_string() && !m.is_object())
      throw Error(400, "invalid_config", "Invalid configured model");
  validate_model_defaults(model_defaults);
  (void)parse_quota_overrides(tier_quotas);
  if (!limits.request_bytes || limits.request_bytes > 64ull * 1024 * 1024 ||
      !limits.object_bytes || !limits.relay_bytes ||
      !limits.queue_size || !limits.queue_seconds ||
      !limits.response_header_seconds ||
      !limits.generation_seconds || !limits.stream_idle_seconds ||
      !limits.max_attempts || limits.max_attempts > 16 ||
      limits.queue_size > 4096 || limits.relay_bytes > limits.object_bytes)
    throw Error(400, "invalid_config", "Inconsistent resource limits");
  if (limits.max_continuation_retries > 16)
    throw Error(400, "invalid_config", "max_continuation_retries must be 0..16");
  if (!limits.max_connections || limits.max_connections > 1024)
    throw Error(400, "invalid_config", "limits.max_connections must be 1..1024");
  if (!limits.http_read_seconds || limits.http_read_seconds > 3600)
    throw Error(400, "invalid_config", "limits.http_read_seconds must be 1..3600");
  if (limits.admission_memory_bytes < 1048576 || limits.admission_memory_bytes > 4294967295ull ||
      limits.admission_memory_bytes < limits.request_bytes)
    throw Error(400, "invalid_config",
                "limits.admission_memory_bytes must be 1048576..4294967295 and at least limits.request_bytes");
  if (limits.tool_registry_size < 64 || limits.tool_registry_size > 65536)
    throw Error(400, "invalid_config", "limits.tool_registry_size must be 64..65536");
  if (cooldown.rate_limit_minute_seconds > 86400 ||
      cooldown.rate_limit_model_seconds > 86400 ||
      cooldown.rate_limit_day_seconds > 86400 ||
      cooldown.permission_seconds > 86400 ||
      cooldown.auth_seconds > 86400 ||
      cooldown.terms_seconds > 86400)
    throw Error(400, "invalid_config", "Cooldown durations must be 0..86400 seconds");
  if (cooldown.probe_interval_seconds > 3600)
    throw Error(400, "invalid_config", "cooldown.probe_interval_seconds must be 0..3600");
  if (cooldown.congestion_window_seconds > 300)
    throw Error(400, "invalid_config", "cooldown.congestion_window_seconds must be 0..300");
  if (proxy_pool.failover_policy != "strict" && proxy_pool.failover_policy != "sticky_failover")
    throw Error(400, "invalid_config", "proxy_pool.failover_policy must be strict or sticky_failover");
  if (proxy_pool.health_check_interval_seconds &&
      (proxy_pool.health_check_interval_seconds < 30 || proxy_pool.health_check_interval_seconds > 86400))
    throw Error(400, "invalid_config", "proxy_pool.health_check_interval_seconds must be 0 or 30..86400");
  if (proxy_pool.health_check_timeout_seconds < 1 || proxy_pool.health_check_timeout_seconds > 60)
    throw Error(400, "invalid_config", "proxy_pool.health_check_timeout_seconds must be 1..60");
  if (!valid_remote_url(proxy_pool.health_check_url, true))
    throw Error(400, "invalid_config",
                "proxy_pool.health_check_url must be an HTTPS URL or a private/loopback HTTP URL without credentials or fragment");
  if (proxy_pool.failure_threshold < 1 || proxy_pool.failure_threshold > 20)
    throw Error(400, "invalid_config", "proxy_pool.failure_threshold must be 1..20");
  if (proxy_pool.recovery_seconds < 10 || proxy_pool.recovery_seconds > 86400)
    throw Error(400, "invalid_config", "proxy_pool.recovery_seconds must be 10..86400");
  if (proxy_pool.proxies.size() > 64)
    throw Error(400, "invalid_config", "proxy_pool.proxies permits at most 64 entries");
  {
    std::set<std::string_view> seen_proxy_ids;
    for (const auto &entry : proxy_pool.proxies) {
      if (!valid_proxy_id(entry.id))
        throw Error(400, "invalid_config", "Invalid proxy_pool proxy id");
      if (!seen_proxy_ids.insert(entry.id).second)
        throw Error(400, "invalid_config", "Duplicate proxy_pool proxy id: " + entry.id);
      if (entry.name.size() > 128)
        throw Error(400, "invalid_config",
                    "proxy_pool proxy \"" + entry.id + "\" name must be at most 128 bytes");
      if (entry.url.empty())
        throw Error(400, "invalid_config",
                    "proxy_pool proxy \"" + entry.id + "\" url is required");
      if (has_redacted_proxy_credentials(entry.url))
        throw Error(400, "invalid_config",
                    "Redacted proxy credentials cannot be saved for proxy_pool proxy \"" + entry.id + "\"");
      const auto parsed = parse_proxy(entry.url);
      if (!parsed)
        throw Error(400, "invalid_config",
                    "Invalid proxy_pool proxy url for \"" + entry.id + "\"");
      if (entry.enabled && entry.relay.value_or(browser_proxy_relay) && !relay_supports(*parsed))
        throw Error(400, "invalid_config",
                    "proxy_pool proxy \"" + entry.id +
                        "\" with relay enabled needs an http:// or socks5:// proxy URL");
    }
  }
  if (logging.level != "debug" && logging.level != "info" &&
      logging.level != "warn" && logging.level != "error")
    throw Error(400, "invalid_config", "logging.level must be debug, info, warn, or error");
  if (logging.http_audit != "off" && logging.http_audit != "errors" &&
      logging.http_audit != "all")
    throw Error(400, "invalid_config", "logging.http_audit must be off, errors, or all");
  if (logging.rotate_mb < 1 || logging.rotate_mb > 128)
    throw Error(400, "invalid_config", "logging.rotate_mb must be 1..128");
  if (logging.keep_files < logs::Journal::min_keep_files ||
      logging.keep_files > logs::Journal::max_keep_files)
    throw Error(400, "invalid_config", "logging.keep_files must be 1..10");
}
std::optional<std::string> Config::authenticate(std::string_view secret) const {
  if (api_key.empty() || secret.empty() || secret.size() > 4096)
    return std::nullopt;
  const auto expected = sha256(api_key);
  const auto presented = sha256(secret);
  if (CRYPTO_memcmp(expected.data(), presented.data(), expected.size()) != 0)
    return std::nullopt;
  // The same configured key keeps tool-signature state across restarts. A
  // rotation gets its own principal, so an old caller cannot share that state.
  return "config-key-" + expected;
}
std::optional<std::string> Config::authenticate_cookie_import(std::string_view secret) const {
  if (cookie_import_key.empty() || secret.empty() || secret.size() > 4096)
    return std::nullopt;
  const auto expected = sha256(cookie_import_key);
  const auto presented = sha256(secret);
  if (CRYPTO_memcmp(expected.data(), presented.data(), expected.size()) != 0)
    return std::nullopt;
  return "cookie-import-key-" + expected;
}
void validate_admin_password(std::string_view next, std::string_view current) {
  if (next.size() < 8 || next.size() > 4096 ||
      std::any_of(next.begin(), next.end(), [](unsigned char ch) { return ch < 33 || ch > 126; }))
    throw Error(400, "admin_password_invalid",
                "The management password must be 8..4096 visible ASCII characters without whitespace");
  if (next == default_admin_key)
    throw Error(400, "admin_password_invalid", "The default management password cannot be reused");
  if (next == current)
    throw Error(400, "admin_password_invalid", "The new management password must differ from the current one");
}
bool local_network_address(std::string_view text) {
  namespace ip = boost::asio::ip;
  boost::system::error_code ec;
  auto address = ip::make_address(std::string(text), ec);
  if (ec) return false;
  if (address.is_v6()) {
    const auto v6 = address.to_v6();
    if (!v6.is_v4_mapped()) {
      const auto bytes = v6.to_bytes();
      // ::1, fe80::/10 link-local and fc00::/7 unique local addresses.
      return v6.is_loopback() || v6.is_link_local() || (bytes[0] & 0xfe) == 0xfc;
    }
    address = ip::make_address_v4(ip::v4_mapped, v6);
  }
  const auto value = address.to_v4().to_uint();
  const auto within = [value](std::uint32_t network, unsigned bits) {
    return (value >> (32 - bits)) == (network >> (32 - bits));
  };
  // Loopback, RFC 1918 private ranges and 169.254/16 link-local.
  return within(0x7f000000, 8) || within(0x0a000000, 8) || within(0xac100000, 12) ||
         within(0xc0a80000, 16) || within(0xa9fe0000, 16);
}
namespace {
bool ascii_ci_equal(std::string_view a, std::string_view b) {
  if (a.size() != b.size()) return false;
  for (std::size_t i = 0; i < a.size(); ++i)
    if (std::tolower(static_cast<unsigned char>(a[i])) !=
        std::tolower(static_cast<unsigned char>(b[i])))
      return false;
  return true;
}
bool parse_remote_url(std::string_view url, bool allow_query, bool &is_https,
                      std::string_view &host_out) {
  if (url.size() > 2048) return false;
  if (url.starts_with("https://")) {
    is_https = true;
    url.remove_prefix(8);
  } else if (url.starts_with("http://")) {
    is_https = false;
    url.remove_prefix(7);
  } else {
    return false;
  }
  for (unsigned char ch : url)
    if (ch <= 32 || ch >= 127 || ch == '\\') return false;
  if (url.find('#') != std::string_view::npos) return false;
  if (!allow_query && url.find('?') != std::string_view::npos) return false;
  const auto end = url.find_first_of("/?");
  const auto authority = url.substr(0, end);
  if (authority.empty() || authority.find('@') != std::string_view::npos ||
      authority.find('*') != std::string_view::npos)
    return false;
  std::string_view host, port;
  if (authority.front() == '[') {
    const auto close = authority.find(']');
    if (close == std::string_view::npos) return false;
    host = authority.substr(1, close - 1);
    boost::system::error_code ec;
    auto address = boost::asio::ip::make_address(std::string(host), ec);
    if (ec || !address.is_v6() || host.find('%') != std::string_view::npos) return false;
    const auto rest = authority.substr(close + 1);
    if (!rest.empty()) {
      if (rest.front() != ':') return false;
      port = rest.substr(1);
      if (port.empty()) return false;
    }
  } else {
    const auto colon = authority.find(':');
    host = authority.substr(0, colon);
    if (colon != std::string_view::npos) {
      port = authority.substr(colon + 1);
      if (port.empty()) return false;
    }
    if (host.empty() || host.size() > 253) return false;
    auto labels = host;
    if (labels.back() == '.') labels.remove_suffix(1);
    if (labels.empty()) return false;
    while (!labels.empty()) {
      const auto dot = labels.find('.');
      const auto label = labels.substr(0, dot);
      if (label.empty() || label.size() > 63 || label.front() == '-' || label.back() == '-')
        return false;
      for (unsigned char ch : label)
        if (!std::isalnum(ch) && ch != '-') return false;
      if (dot == std::string_view::npos) break;
      labels.remove_prefix(dot + 1);
    }
  }
  if (!port.empty()) {
    unsigned value = 0;
    for (unsigned char ch : port) {
      if (ch < '0' || ch > '9') return false;
      value = value * 10 + (ch - '0');
      if (value > 65535) return false;
    }
    if (!value) return false;
  }
  host_out = host;
  return true;
}
bool host_is_local(std::string_view host) {
  if (!host.empty() && host.back() == '.') host.remove_suffix(1);
  return ascii_ci_equal(host, "localhost") || local_network_address(host);
}
} // namespace
bool valid_remote_url(std::string_view url, bool allow_query) {
  bool is_https = false;
  std::string_view host;
  if (!parse_remote_url(url, allow_query, is_https, host)) return false;
  return is_https || host_is_local(host);
}
bool is_local_http_url(std::string_view url) {
  bool is_https = false;
  std::string_view host;
  if (!parse_remote_url(url, true, is_https, host)) return false;
  return !is_https && host_is_local(host);
}
std::string rewrite_github_url(std::string_view url, std::string_view mirror) {
  if (mirror.empty()) return std::string(url);
  if (!url.starts_with("https://github.com/") &&
      !url.starts_with("https://raw.githubusercontent.com/"))
    return std::string(url);
  constexpr std::string_view placeholder = "{url}";
  if (mirror.find(placeholder) != std::string_view::npos) {
    std::string out;
    out.reserve(mirror.size() + url.size());
    std::size_t cursor = 0;
    while (cursor < mirror.size()) {
      const auto next = mirror.find(placeholder, cursor);
      if (next == std::string_view::npos) {
        out.append(mirror.substr(cursor));
        break;
      }
      out.append(mirror.substr(cursor, next - cursor));
      out.append(url);
      cursor = next + placeholder.size();
    }
    return out;
  }
  std::string out(mirror);
  if (!out.ends_with('/')) out.push_back('/');
  out.append(url);
  return out;
}
std::optional<std::string> Config::authenticate_admin(std::string_view secret) const {
  if (admin_key.empty() || secret.empty() || secret.size() > 4096) return std::nullopt;
  const auto expected = sha256(admin_key);
  const auto presented = sha256(secret);
  if (CRYPTO_memcmp(expected.data(), presented.data(), expected.size()) != 0) return std::nullopt;
  return "admin-key-" + expected;
}
} // namespace ais2api
