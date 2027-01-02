// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#include "ais2api/runtime.hpp"
#include <catch2/catch_test_macros.hpp>
#include <future>
#ifndef _WIN32
#include <sys/stat.h>
#include <unistd.h>
#endif
using namespace ais2api;
namespace {
struct RuntimeDirectory {
  fs::path path = fs::temp_directory_path() / ("ais2api-ipc-" + random_hex(8));
  RuntimeDirectory() { fs::create_directories(path); }
  ~RuntimeDirectory() {
    std::error_code ec;
    fs::remove_all(path, ec);
  }
  Config config() {
    Config c;
    c.data_dir = path;
    c.config_file = path / "config.json";
    return c;
  }
};
} // namespace
TEST_CASE("instance lock excludes a second owner and releases on destruction") {
  RuntimeDirectory directory;
  {
    InstanceLock first(directory.path);
    try {
      InstanceLock second(directory.path);
      FAIL("Duplicate instance acquired lock");
    } catch (const Error &e) {
      CHECK(e.status == 409);
      CHECK(e.code == "already_running");
    }
  }
  CHECK_NOTHROW(InstanceLock(directory.path));
  CHECK(fs::is_regular_file(executable_path()));
}
TEST_CASE("local control performs framed JSON roundtrip without HTTP") {
  RuntimeDirectory directory;
  auto config = directory.config();
  ControlServer server(config, [](const json::object &command) {
    return json::object{{"echo", command}};
  });
  for (int i = 0; i < 8; ++i) {
    auto answer = local_call(
        config, {{"command", "stats"}, {"value", i}, {"unicode", "日本語"}});
    CHECK(answer.at("echo").as_object().at("value") == i);
    CHECK(answer.at("echo").as_object().at("unicode") == "日本語");
  }
}
TEST_CASE("local control preserves typed errors and hides unexpected exception "
          "contents") {
  RuntimeDirectory directory;
  auto config = directory.config();
  ControlServer server(config, [](const json::object &command) -> json::object {
    if (string_or(command, "command") == "typed")
      throw Error(409, "busy", "Operation is busy");
    throw std::runtime_error("secret internal credential");
  });
  try {
    local_call(config, {{"command", "typed"}});
    FAIL("Expected handler error");
  } catch (const Error &e) {
    CHECK(e.status == 409);
    CHECK(e.code == "busy");
    CHECK(std::string(e.what()) == "Operation is busy");
  }
  try {
    local_call(config, {{"command", "unexpected"}});
    FAIL("Expected handler error");
  } catch (const Error &e) {
    CHECK(e.status == 500);
    CHECK(std::string(e.what()).find("credential") == std::string::npos);
  }
}
TEST_CASE("local control refuses oversized requests and responses") {
  RuntimeDirectory directory;
  auto config = directory.config();
  ControlServer server(config, [](const json::object &) -> json::object {
    return {{"large", std::string(4 * 1024 * 1024, 'x')}};
  });
  try {
    local_call(config, {{"large", std::string(4 * 1024 * 1024, 'y')}});
    FAIL("Oversized request accepted");
  } catch (const Error &e) {
    CHECK(e.status == 413);
  }
  try {
    local_call(config, {{"small", true}});
    FAIL("Oversized response accepted");
  } catch (const Error &e) {
    CHECK(e.status == 413);
  }
}
TEST_CASE("control destructor cancels an idle listener promptly") {
  RuntimeDirectory directory;
  auto config = directory.config();
  auto start = Clock::now();
  {
    ControlServer server(config,
                         [](const json::object &) { return json::object{}; });
  }
  CHECK(Clock::now() - start < std::chrono::seconds(2));
}
TEST_CASE("local service absence has a distinct offline fallback error") {
  RuntimeDirectory directory;
  auto config = directory.config();
  try {
    local_call(config, {{"command", "stats"}});
    FAIL("Expected absent service");
  } catch (const Error &e) {
    CHECK(e.status == 503);
    CHECK(e.code == "not_running");
  }
}
TEST_CASE("local control endpoint cannot be replaced by a second server") {
  RuntimeDirectory directory;
  auto config = directory.config();
  ControlServer first(
      config, [](const json::object &) { return json::object{{"ok", true}}; });
  CHECK_THROWS_AS(
      ControlServer(config,
                    [](const json::object &) { return json::object{}; }),
      Error);
  CHECK(local_call(config, {}).at("ok").as_bool());
}

#ifndef _WIN32
TEST_CASE("deep portable data paths retain owned Unix control sockets", "[control][portable]") {
  RuntimeDirectory directory;
  auto config = directory.config();
  config.data_dir /= std::string(64, 'a');
  config.data_dir /= std::string(64, 'b');
  config.data_dir /= std::string(64, 'c');
  const auto cwd = fs::current_path();
  {
    InstanceLock owner(config.data_dir);
    CHECK_THROWS_AS(InstanceLock(config.data_dir), Error);
    ControlServer server(config, [](const json::object &command) {
      return json::object{{"echo", command}};
    });
    struct stat endpoint{};
    REQUIRE(::lstat((config.data_dir / "control.sock").c_str(), &endpoint) == 0);
    CHECK(S_ISSOCK(endpoint.st_mode));
    CHECK((endpoint.st_mode & 0777) == 0600);
    CHECK(endpoint.st_uid == ::geteuid());
    for (int i = 0; i < 4; ++i)
      CHECK(local_call(config, {{"value", i}}).at("echo").as_object().at("value") == i);
    CHECK_THROWS_AS(ControlServer(config, [](const json::object &) { return json::object{}; }), Error);
    CHECK(local_call(config, {{"alive", true}}).at("echo").as_object().at("alive").as_bool());
  }
  CHECK_FALSE(fs::exists(config.data_dir / "control.sock"));
  CHECK_NOTHROW(InstanceLock(config.data_dir));
  CHECK(fs::current_path() == cwd);
  auto alias = config.data_dir.parent_path() / "directory-alias";
  fs::create_directory_symlink(config.data_dir, alias);
  config.data_dir = alias;
  CHECK_THROWS_AS(ControlServer(config, [](const json::object &) { return json::object{}; }), Error);
  CHECK_THROWS_AS(local_call(config, {}), Error);
}
#endif

TEST_CASE("child_overrides round-trips every non-version key of Config::to_json without drift",
          "[runtime][config]") {
  RuntimeDirectory directory;
  auto base = Config::load(directory.path / "config.json");
  base.data_dir = directory.path / "base-data";
  base.save();
  base = Config::load(base.config_file);
  CHECK(child_overrides(base).empty());

  auto modified = base;
  modified.bind = "0.0.0.0";
  modified.port = 18499;
  modified.api_key = "child-api-key";
  modified.admin_key = "child-admin-key-123";
  modified.admin_http_enabled = false;
  modified.admin_origins = json::array{"https://admin.example.com"};
  modified.api_origins = json::array{"https://api.example.com", "*"};
  modified.cookie_import_key = "child-import-key";
  modified.cookie_import_max_accounts = 12;
  modified.cookie_import_timeout_seconds = 95;
  modified.data_dir = directory.path / "override-data";
  modified.browser_executable = directory.path / "fake-camoufox";
  modified.default_account_backend = "spidermonkey";
  modified.proxy = "http://127.0.0.1:7890";
  modified.browser_proxy_relay = true;
  modified.headless = false;
  modified.ignore_unsupported_parameters = true;
  modified.search_model_drop_functions = false;
  modified.expose_search_variants = false;
  modified.default_safety_threshold = "BLOCK_ONLY_HIGH";
  modified.backend_failover_seconds = 3600;
  modified.continuation_retry_enabled = false;
  modified.browser_idle_seconds = 120;
  modified.nonstream_keepalive_seconds = 15;
  modified.request_retention_days = 30;
  modified.limits.request_bytes = 16 * 1024 * 1024;
  modified.limits.object_bytes = 32 * 1024 * 1024;
  modified.limits.relay_bytes = 512 * 1024;
  modified.limits.queue_size = 16;
  modified.limits.queue_seconds = 45;
  modified.limits.response_header_seconds = 60;
  modified.limits.generation_seconds = 300;
  modified.limits.stream_idle_seconds = 180;
  modified.limits.max_attempts = 5;
  modified.limits.max_continuation_retries = 0;
  modified.limits.max_connections = 64;
  modified.limits.http_read_seconds = 45;
  modified.limits.admission_memory_bytes = 128 * 1024 * 1024;
  modified.limits.tool_registry_size = 512;
  modified.cooldown.enabled = false;
  modified.cooldown.rate_limit_minute_seconds = 15;
  modified.cooldown.rate_limit_model_seconds = 10;
  modified.cooldown.rate_limit_day_seconds = 120;
  modified.cooldown.daily_reset_cooldown_enabled = false;
  modified.cooldown.permission_seconds = 400;
  modified.cooldown.auth_seconds = 500;
  modified.cooldown.terms_seconds = 900;
  modified.cooldown.respect_retry_after = false;
  modified.cooldown.probe_interval_seconds = 40;
  modified.cooldown.congestion_window_seconds = 45;
  modified.downloads.github_mirror = "https://mirror.example.com/gh";
  modified.catalogs.pricing_url = "";
  modified.catalogs.quota_url = "http://127.0.0.1:9001/quota.json";
  modified.proxy_pool.enabled = true;
  modified.proxy_pool.failover_policy = "sticky_failover";
  modified.proxy_pool.health_check_interval_seconds = 600;
  modified.proxy_pool.health_check_timeout_seconds = 25;
  modified.proxy_pool.health_check_url = "http://127.0.0.1:9002/hc";
  modified.proxy_pool.failure_threshold = 7;
  modified.proxy_pool.recovery_seconds = 900;
  modified.logging.level = "debug";
  modified.logging.http_audit = "all";
  modified.logging.rotate_mb = 16;
  modified.logging.keep_files = 4;
  modified.logging.mirror_to_service_log = true;
  modified.model_aliases = json::object{{"fast", "gemini-2.5-flash"}};
  modified.configured_models = json::array{"gemini-2.5-flash"};
  modified.model_defaults =
      json::object{{"*", json::object{{"generationConfig", json::object{{"temperature", 0.2}}}}}};
  modified.tier_quotas = json::object{
      {"gemini-2.5-flash",
       json::object{{"free", json::object{{"requests", 10}, {"tokens", 10000}}}}}};
  modified.validate();

  // Prove the fixture mutated every single non-version top-level and nested key.
  const auto base_json = base.to_json();
  const auto modified_json = modified.to_json();
  for (const auto &entry : modified_json) {
    if (entry.key() == "version")
      continue;
    CAPTURE(entry.key());
    REQUIRE(entry.value() != base_json.at(entry.key()));
    if (entry.key() == "limits" || entry.key() == "cooldown" ||
        entry.key() == "downloads" || entry.key() == "catalogs" ||
        entry.key() == "proxy_pool" || entry.key() == "logging") {
      const auto &sub_base = base_json.at(entry.key()).as_object();
      for (const auto &sub : entry.value().as_object()) {
        if (entry.key() == "proxy_pool" && sub.key() == "proxies")
          continue;
        CAPTURE(sub.key());
        REQUIRE(sub.value() != sub_base.at(sub.key()));
      }
    }
  }

  const auto env_overrides = child_overrides(modified);
  REQUIRE_FALSE(env_overrides.empty());

  struct EnvGuard {
    std::map<std::string, std::optional<std::string>> previous;
    void apply(const std::map<std::string, std::string> &values) {
      for (const auto &[k, v] : values) {
        if (!previous.contains(k)) {
          const char *existing = std::getenv(k.c_str());
          previous[k] = existing ? std::optional<std::string>(existing) : std::nullopt;
        }
#ifdef _WIN32
        _putenv_s(k.c_str(), v.c_str());
#else
        setenv(k.c_str(), v.c_str(), 1);
#endif
      }
    }
    ~EnvGuard() {
      for (const auto &[k, prev] : previous) {
#ifdef _WIN32
        _putenv_s(k.c_str(), prev ? prev->c_str() : "");
#else
        if (prev) setenv(k.c_str(), prev->c_str(), 1);
        else unsetenv(k.c_str());
#endif
      }
    }
  } guard;
  guard.apply(env_overrides);

  const auto reloaded = Config::load(base.config_file);
  CHECK(reloaded.to_json() == modified.to_json());
}

TEST_CASE("ControlServer shuts down promptly without idle polling delay", "[control]") {
  RuntimeDirectory directory;
  auto config = directory.config();
  std::chrono::milliseconds total_stop{0};
  for (int cycle = 0; cycle < 3; ++cycle) {
    auto server = std::make_unique<ControlServer>(
        config, [cycle](const json::object &command) {
          return json::object{{"cycle", cycle}, {"echo", command}};
        });
    const auto reply = local_call(config, {{"ping", cycle}});
    REQUIRE(reply.at("cycle").as_int64() == cycle);
    // Allow the worker thread to park in its blocking idle wait.
    std::this_thread::sleep_for(std::chrono::milliseconds(15));
    const auto t0 = Clock::now();
    server.reset();
    total_stop += std::chrono::duration_cast<std::chrono::milliseconds>(Clock::now() - t0);
  }
  // Event/pipe wake should complete almost instantaneously across all 3 cycles.
  CHECK(total_stop < std::chrono::milliseconds(300));
  try {
    local_call(config, {{"command", "status"}});
    FAIL("expected stopped control server to reject local_call");
  } catch (const Error &e) {
    CHECK(e.status == 503);
    CHECK(e.code == "not_running");
  }
}
