// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
#include "ais2api/management.hpp"
#include "ais2api/proxy.hpp"
#include "ais2api/runtime.hpp"
#include <catch2/catch_test_macros.hpp>
#include <cstdlib>
#ifdef _WIN32
#include <windows.h>
#include <aclapi.h>
#endif
using namespace ais2api;
namespace {
struct AdminDirectory {
    fs::path path = fs::temp_directory_path() / ("ais2api-admin-config-" + random_hex(8));
    AdminDirectory() { fs::create_directories(path); }
    ~AdminDirectory() { std::error_code ec; fs::remove_all(path, ec); }
};
struct CompatibilityEnvironment {
    const char* key;
    std::optional<std::string> previous;
    explicit CompatibilityEnvironment(const char* name = "AIS2API_IGNORE_UNSUPPORTED_PARAMETERS") : key(name) {
        if (const auto* value = std::getenv(key)) previous = value;
        set("");
    }
    ~CompatibilityEnvironment() { set(previous ? previous->c_str() : ""); }
    void set(const char* value) {
#ifdef _WIN32
        _putenv_s(key, value);
#else
        if (*value) setenv(key, value, 1);
        else unsetenv(key);
#endif
    }
};
}
TEST_CASE("unsupported parameter compatibility config persists and updates without restart", "[config][admin]") {
    CompatibilityEnvironment environment;
    AdminDirectory dir;
    auto cfg = Config::load(dir.path / "config.json");
    CHECK_FALSE(Config{}.ignore_unsupported_parameters);
    CHECK_FALSE(cfg.ignore_unsupported_parameters);
    CHECK(cfg.to_json().at("ignore_unsupported_parameters") == false);
    auto enabled = cfg.patched({{"ignore_unsupported_parameters", true}});
    CHECK(enabled.ignore_unsupported_parameters);
    CHECK_FALSE(restart_required(cfg, enabled));
    enabled.save();
    CHECK(Config::load(cfg.config_file).ignore_unsupported_parameters);
    CHECK(json::parse(read_file(cfg.config_file)).as_object().at("ignore_unsupported_parameters") == true);
    auto disabled = enabled.patched({{"ignore_unsupported_parameters", false}});
    CHECK_FALSE(disabled.ignore_unsupported_parameters);
    CHECK_FALSE(restart_required(enabled, disabled));
    for (const auto& invalid : json::array{0, 1, "true", nullptr, json::array{}, json::object{}})
        CHECK_THROWS_AS(cfg.patched({{"ignore_unsupported_parameters", invalid}}), Error);

    environment.set("false");
    CHECK_FALSE(Config::load(cfg.config_file).ignore_unsupported_parameters);
    CHECK(Config::load(cfg.config_file, {{"ignore_unsupported_parameters", true}}).ignore_unsupported_parameters);
    environment.set("true");
    CHECK(Config::load(dir.path / "missing.json").ignore_unsupported_parameters);
    for (const auto* invalid : {"1", "\"true\"", "null", "invalid"}) {
        environment.set(invalid);
        CHECK_THROWS_AS(Config::load(cfg.config_file), Error);
    }
    CHECK(json::parse(read_file(cfg.config_file)).as_object().at("ignore_unsupported_parameters") == true);
}
TEST_CASE("removed Chromium DevTools origins and site isolation keys are migrated on load and rejected on patch", "[config][admin][browser]") {
    AdminDirectory dir;
    auto cfg = Config::load(dir.path / "config.json");
    CHECK_FALSE(cfg.to_json().contains("browser_remote_allow_origins"));
    CHECK_FALSE(cfg.to_json().contains("browser_site_isolation"));
    for (const auto& removed : json::array{true, false})
        for (auto key : {"browser_remote_allow_origins", "browser_site_isolation"})
            CHECK_THROWS_AS(cfg.patched({{key, removed}}), Error);
    atomic_write(cfg.config_file, R"({"version":1,"browser_remote_allow_origins":true,"browser_site_isolation":false})");
    auto migrated = Config::load(cfg.config_file);
    CHECK(migrated.default_account_backend == "auto");
    auto persisted = json::parse(read_file(cfg.config_file)).as_object();
    CHECK_FALSE(persisted.contains("browser_remote_allow_origins"));
    CHECK_FALSE(persisted.contains("browser_site_isolation"));
    CHECK_FALSE(persisted.contains("browser_backend"));
    CHECK(persisted.at("default_account_backend") == "auto");
}
TEST_CASE("legacy browser_backend migrates to default_account_backend auto and rejects legacy overrides", "[config][admin][browser]") {
    AdminDirectory dir;
    atomic_write(dir.path / "config.json", R"({"version":1,"browser_backend":"cloakbrowser"})");
    auto cfg = Config::load(dir.path / "config.json");
    CHECK(Config{}.default_account_backend == "auto");
    CHECK(cfg.default_account_backend == "auto");
    CHECK(cfg.to_json().at("default_account_backend") == "auto");
    CHECK_FALSE(cfg.to_json().contains("browser_backend"));
    const auto persisted_cloak = json::parse(read_file(cfg.config_file)).as_object();
    CHECK(persisted_cloak.at("default_account_backend") == "auto");
    CHECK_FALSE(persisted_cloak.contains("browser_backend"));

    atomic_write(dir.path / "config.json", R"({"version":1,"browser_backend":"camoufox"})");
    auto migrated_cam = Config::load(dir.path / "config.json");
    CHECK(migrated_cam.default_account_backend == "auto");
    CHECK_FALSE(json::parse(read_file(cfg.config_file)).as_object().contains("browser_backend"));

    auto camoufox = cfg.patched({{"default_account_backend", "camoufox"}});
    CHECK(camoufox.default_account_backend == "camoufox");
    CHECK_FALSE(restart_required(cfg, camoufox));
    auto sm = cfg.patched({{"default_account_backend", "spidermonkey"}});
    CHECK(sm.default_account_backend == "spidermonkey");
    CHECK_FALSE(restart_required(cfg, sm));
    for (const auto& invalid : json::array{"", "cloakbrowser", "firefox", "Camoufox", 1, nullptr, json::array{}})
        CHECK_THROWS_AS(cfg.patched({{"default_account_backend", invalid}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"browser_backend", "camoufox"}}), Error);
    CHECK_THROWS_AS(Config::load(cfg.config_file, {{"browser_backend", "cloakbrowser"}}), Error);
}
TEST_CASE("AIS2API_DEFAULT_ACCOUNT_BACKEND takes precedence over legacy AIS2API_BROWSER_BACKEND", "[config][admin][browser]") {
    CompatibilityEnvironment legacy_env("AIS2API_BROWSER_BACKEND");
    CompatibilityEnvironment primary_env("AIS2API_DEFAULT_ACCOUNT_BACKEND");
    AdminDirectory dir;
    Config::load(dir.path / "config.json").save();
    legacy_env.set("cloakbrowser");
    const auto cfg = Config::load(dir.path / "config.json");
    CHECK(cfg.default_account_backend == "auto");
    CHECK(json::parse(read_file(cfg.config_file)).as_object().at("default_account_backend") == "auto");
    legacy_env.set("spidermonkey");
    CHECK(Config::load(dir.path / "config.json").default_account_backend == "spidermonkey");
    primary_env.set("camoufox");
    CHECK(Config::load(dir.path / "config.json").default_account_backend == "camoufox");
    primary_env.set("");
    legacy_env.set("chromium");
    CHECK_THROWS_AS(Config::load(dir.path / "config.json"), Error);
}
TEST_CASE("search model function policy defaults to dropping functions and updates without restart", "[config][admin][search-model]") {
    AdminDirectory dir;
    auto cfg = Config::load(dir.path / "config.json");
    CHECK(Config{}.search_model_drop_functions);
    CHECK(cfg.search_model_drop_functions);
    CHECK(cfg.to_json().at("search_model_drop_functions") == true);
    auto keep = cfg.patched({{"search_model_drop_functions", false}});
    CHECK_FALSE(keep.search_model_drop_functions);
    CHECK_FALSE(restart_required(cfg, keep));
    keep.save();
    CHECK_FALSE(Config::load(cfg.config_file).search_model_drop_functions);
    CHECK(json::parse(read_file(cfg.config_file)).as_object().at("search_model_drop_functions") == false);
    for (const auto& invalid : json::array{0, "false", nullptr, json::object{}})
        CHECK_THROWS_AS(cfg.patched({{"search_model_drop_functions", invalid}}), Error);
}
TEST_CASE("continuation retry settings persist, validate and reload without restart", "[config][admin][continuation-retry]") {
    CompatibilityEnvironment enabled_env("AIS2API_CONTINUATION_RETRY_ENABLED");
    CompatibilityEnvironment count_env("AIS2API_MAX_CONTINUATION_RETRIES");
    AdminDirectory dir;
    auto cfg = Config::load(dir.path / "config.json");
    CHECK(cfg.continuation_retry_enabled);
    CHECK(cfg.limits.max_continuation_retries == 1);
    auto disabled = cfg.patched({{"continuation_retry_enabled", false},
                                 {"limits", json::object{{"max_continuation_retries", 3}}}});
    CHECK_FALSE(disabled.continuation_retry_enabled);
    CHECK(disabled.limits.max_continuation_retries == 3);
    CHECK_FALSE(restart_required(cfg, disabled));
    disabled.save();
    auto loaded = Config::load(cfg.config_file);
    CHECK_FALSE(loaded.continuation_retry_enabled);
    CHECK(loaded.limits.max_continuation_retries == 3);
    CHECK(loaded.patched({{"continuation_retry_enabled", true}}).limits.max_continuation_retries == 3);
    for (const auto& invalid : json::array{0, 1, "true", nullptr, json::array{}, json::object{}})
        CHECK_THROWS_AS(cfg.patched({{"continuation_retry_enabled", invalid}}), Error);
    for (const auto& invalid : json::array{17, -1, 4294967296LL, true, "3", nullptr, 1.5})
        CHECK_THROWS_AS(disabled.patched({{"limits", json::object{{"max_continuation_retries", invalid}}}}), Error);
    for (unsigned count : {0u, 1u, 16u}) {
        auto valid = cfg.patched({{"limits", json::object{{"max_continuation_retries", count}}}});
        CHECK(valid.limits.max_continuation_retries == count);
    }
    Config direct = disabled;
    direct.limits.max_continuation_retries = 0;
    CHECK_NOTHROW(direct.validate());
    direct.limits.max_continuation_retries = 17;
    CHECK_THROWS_AS(direct.validate(), Error);
    enabled_env.set("true");
    count_env.set("2");
    auto overridden = Config::load(cfg.config_file);
    CHECK(overridden.continuation_retry_enabled);
    CHECK(overridden.limits.max_continuation_retries == 2);
    CHECK_FALSE(Config::load(cfg.config_file, {{"continuation_retry_enabled", false}}).continuation_retry_enabled);
    count_env.set("17");
    CHECK_THROWS_AS(Config::load(cfg.config_file), Error);
    count_env.set("1");
    enabled_env.set("1");
    CHECK_THROWS_AS(Config::load(cfg.config_file), Error);
    auto persisted = json::parse(read_file(cfg.config_file));
    CHECK(persisted.at("continuation_retry_enabled") == false);
    CHECK(persisted.at("limits").at("max_continuation_retries") == 3);
}

TEST_CASE("idle browser release is off by default and updates without restart", "[config][admin][idle-release]") {
    AdminDirectory dir;
    auto cfg = Config::load(dir.path / "config.json");
    CHECK(Config{}.browser_idle_seconds == 0);
    CHECK(cfg.browser_idle_seconds == 0);
    CHECK(cfg.to_json().at("browser_idle_seconds") == 0);
    auto enabled = cfg.patched({{"browser_idle_seconds", 900}});
    CHECK(enabled.browser_idle_seconds == 900);
    CHECK_FALSE(restart_required(cfg, enabled));
    enabled.save();
    CHECK(Config::load(cfg.config_file).browser_idle_seconds == 900);
    CHECK(json::parse(read_file(cfg.config_file)).as_object().at("browser_idle_seconds") == 900);
    CHECK(Config::load(cfg.config_file, {{"browser_idle_seconds", 0}}).browser_idle_seconds == 0);
    for (const auto& valid : json::array{0, 10, 86400})
        CHECK_NOTHROW(cfg.patched({{"browser_idle_seconds", valid}}));
    for (const auto& invalid : json::array{1, 9, 86401, -1, 4294967296LL, true, "900", nullptr, 1.5})
        CHECK_THROWS_AS(cfg.patched({{"browser_idle_seconds", invalid}}), Error);
    Config direct = cfg;
    direct.browser_idle_seconds = 5;
    CHECK_THROWS_AS(direct.validate(), Error);
}
TEST_CASE("management config authentication and origins are independent", "[config][admin]") {
    AdminDirectory dir;
    auto cfg = Config::load(dir.path / "config.json");
    CHECK_FALSE(cfg.authenticate_admin(""));
    cfg = cfg.patched({{"api_key", "api-test"}, {"admin_key", "admin-test"},
                       {"admin_origins", json::array{"http://localhost:8080", "https://example.com", "http://[::1]:3000"}}});
    CHECK(cfg.authenticate_admin("admin-test"));
    CHECK_FALSE(cfg.authenticate_admin("api-test"));
    CHECK_FALSE(cfg.authenticate("admin-test"));
    CHECK(cfg.to_json().at("admin_origins") == cfg.admin_origins);
    Store store(dir.path / "data");
    auto shown = manage(store, cfg, {{"command", "config.show"}});
    CHECK(shown.at("config").as_object().at("admin_key") == "***");
    for (const auto& value : json::array{7, true, json::object{}, "https://example.com/", "https://user@example.com", "https://*.example.com", "https://example.com?x", "https://example.com#x", "ftp://example.com", "https://example.com:99999", "https://example.com:", "https://bad..example"})
        CHECK_THROWS_AS(cfg.patched({{"admin_origins", json::array{value}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"admin_origins", "https://example.com"}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"admin_key", "with space"}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"admin_key", 7}}), Error);
}
TEST_CASE("management config patches validate without file changes", "[config][admin]") {
    AdminDirectory dir;
    auto cfg = Config::load(dir.path / "config.json");
    cfg.model_aliases = {{"old", "model"}};
    cfg.model_defaults = {{"old", json::object{{"generationConfig", json::object{{"temperature", 0.5}}}}}};
    auto patched = cfg.patched({{"limits", json::object{{"queue_size", 12}}},
        {"model_aliases", json::object{{"new", "replacement"}}}, {"model_defaults", json::object{}}});
    CHECK(patched.limits.queue_size == 12);
    CHECK(patched.limits.request_bytes == cfg.limits.request_bytes);
    CHECK_FALSE(patched.model_aliases.contains("old"));
    CHECK(patched.model_defaults.empty());
    CHECK_FALSE(fs::exists(cfg.config_file));
    CHECK_FALSE(restart_required(cfg, patched));
    CHECK(restart_required(cfg, cfg.patched({{"port", 18000}})));
    for (const auto& patch : std::vector<json::object>{
        {{"unknown", 1}}, {{"limits", json::object{{"unknown", 1}}}},
        {{"limits", json::object{{"queue_size", "12"}}}}, {{"limits", json::object{{"queue_size", 0}}}},
        {{"limits", false}}, {{"headless", 1}}, {{"model_aliases", json::object{{"x", 1}}}},
        {{"api_key", "***"}}, {{"cookie_import_key", "***"}}, {{"admin_key", "***"}}})
        CHECK_THROWS_AS(cfg.patched(patch), Error);
}
TEST_CASE("account metadata updates validate input and unknown ids", "[management][admin]") {
    AdminDirectory dir;
    auto cfg = Config::load(dir.path / "config.json");
    Store store(dir.path / "data");
    CHECK_THROWS_AS(manage(store, cfg, {{"command", "accounts.update"}, {"id", "missing"}, {"name", "updated"}}), Error);
    Account account;
    account.id = "test-account";
    account.name = "before";
    account.storage_state = {{"cookies", json::array{json::object{{"name", "SID"},
        {"value", "synthetic"}, {"domain", ".google.com"}, {"path", "/"}, {"secure", true}}}},
        {"origins", json::array{}}};
    store.put_account(account);
    auto result = manage(store, cfg, {{"command", "accounts.update"}, {"id", account.id}, {"name", "after"}, {"disabled", true}});
    CHECK(result.at("ok") == true);
    CHECK_FALSE(result.contains("storage_state"));
    CHECK(store.account(account.id).name == "after");
    CHECK(store.account(account.id).disabled);
    for (const auto& patch : std::vector<json::object>{ {{"name", 7}}, {{"disabled", "false"}}, {{"storage_state", json::object{}}} }) {
        auto command = patch; command["command"] = "accounts.update"; command["id"] = account.id;
        CHECK_THROWS_AS(manage(store, cfg, command), Error);
    }
}
TEST_CASE("new configurations start with the default management password", "[config][admin]") {
    AdminDirectory dir;
    auto fresh = Config::load(dir.path / "config.json");
    CHECK(fresh.admin_key == default_admin_key);
    CHECK(fresh.admin_key_is_default());
    CHECK(fresh.authenticate_admin("admin"));
    fresh.save();
    CHECK(Config::load(fresh.config_file).admin_key_is_default());
    // Existing files keep their value: an empty key still disables management.
    auto existing = fresh;
    existing.admin_key.clear();
    existing.save();
    const auto before = read_file(existing.config_file);
    auto reloaded = Config::load(existing.config_file);
    CHECK(reloaded.admin_key.empty());
    CHECK_FALSE(reloaded.authenticate_admin("admin"));
    CHECK(read_file(existing.config_file) == before);
    // The default can never be configured again through a patch.
    CHECK_THROWS_AS(reloaded.patched({{"admin_key", "admin"}}), Error);
    CHECK(reloaded.patched({{"admin_key", "replacement-admin"}}).admin_key == "replacement-admin");
}
TEST_CASE("new configurations default to auto account backend in every build", "[config]") {
#ifdef AIS2API_DEV_BUNDLE
    CHECK(build_mode() == "dev");
#else
    CHECK(build_mode() == "release");
#endif
    AdminDirectory dir;
    auto fresh = Config::load(dir.path / "config.json");
    CHECK(fresh.default_account_backend == "auto");
    fresh.save();
    CHECK(Config::load(fresh.config_file).default_account_backend == "auto");
    atomic_write(fresh.config_file, R"({"version":1})");
    CHECK(Config::load(fresh.config_file).default_account_backend == "auto");
}
TEST_CASE("management password replacement policy", "[config][admin]") {
    CHECK_NOTHROW(validate_admin_password("strong-password-1", "admin"));
    for (const auto* rejected : {"", "short", "1234567", "admin", "with space1", "tab\tpassword"})
        CHECK_THROWS_AS(validate_admin_password(rejected, "admin"), Error);
    CHECK_THROWS_AS(validate_admin_password("same-password", "same-password"), Error);
    CHECK_THROWS_AS(validate_admin_password(std::string(4097, 'x'), "admin"), Error);
    CHECK_NOTHROW(validate_admin_password(std::string(4096, 'x'), "admin"));
    try {
        validate_admin_password("short", "admin");
    } catch (const Error& error) {
        CHECK(error.status == 400);
        CHECK(error.code == "admin_password_invalid");
    }
}
TEST_CASE("default management password peers are limited to local networks", "[config][admin]") {
    for (const auto* local : {"127.0.0.1", "127.8.9.10", "::1", "10.1.2.3", "172.16.0.1", "172.31.255.254",
                              "192.168.1.20", "169.254.3.4", "fe80::1", "fd12:3456::1", "fc00::1",
                              "::ffff:192.168.0.2", "::ffff:127.0.0.1"})
        CHECK(local_network_address(local));
    for (const auto* remote : {"8.8.8.8", "172.15.255.255", "172.32.0.1", "100.64.0.1", "192.169.0.1",
                               "11.0.0.1", "2001:4860::8888", "::ffff:8.8.8.8", "::", "0.0.0.0",
                               "not-an-address", ""})
        CHECK_FALSE(local_network_address(remote));
}
TEST_CASE("non-streaming keepalive is off by default and updates without restart", "[config][admin][keepalive]") {
    CompatibilityEnvironment environment("AIS2API_NONSTREAM_KEEPALIVE_SECONDS");
    AdminDirectory dir;
    auto cfg = Config::load(dir.path / "config.json");
    CHECK(Config{}.nonstream_keepalive_seconds == 0);
    CHECK(cfg.to_json().at("nonstream_keepalive_seconds") == 0);
    auto enabled = cfg.patched({{"nonstream_keepalive_seconds", 10}});
    CHECK(enabled.nonstream_keepalive_seconds == 10);
    CHECK_FALSE(restart_required(cfg, enabled));
    enabled.save();
    CHECK(Config::load(cfg.config_file).nonstream_keepalive_seconds == 10);
    for (const auto& valid : json::array{0, 1, 120})
        CHECK_NOTHROW(cfg.patched({{"nonstream_keepalive_seconds", valid}}));
    for (const auto& invalid : json::array{121, -1, true, "10", nullptr, 1.5})
        CHECK_THROWS_AS(cfg.patched({{"nonstream_keepalive_seconds", invalid}}), Error);
    environment.set("30");
    CHECK(Config::load(cfg.config_file).nonstream_keepalive_seconds == 30);
    environment.set("121");
    CHECK_THROWS_AS(Config::load(cfg.config_file), Error);
    Config direct = cfg;
    direct.nonstream_keepalive_seconds = 121;
    CHECK_THROWS_AS(direct.validate(), Error);
}
TEST_CASE("config patches enforce admin_key length policy and request_bytes upper bound", "[config][admin]") {
    AdminDirectory dir;
    auto cfg = Config::load(dir.path / "config.json");
    for (const auto* rejected : {"short", "1234567", "admin", "bad key 1"}) {
        try {
            (void)cfg.patched({{"admin_key", rejected}});
            FAIL("Weak admin_key accepted in patch");
        } catch (const Error& error) {
            CHECK(error.status == 400);
            CHECK(error.code == "admin_password_invalid");
        }
    }
    CHECK(cfg.patched({{"admin_key", ""}}).admin_key.empty());
    CHECK(cfg.patched({{"admin_key", "eightchr"}}).admin_key == "eightchr");

    auto at_limit = cfg.patched({{"limits", json::object{{"request_bytes", 64ull * 1024 * 1024}}}});
    CHECK(at_limit.limits.request_bytes == 64ull * 1024 * 1024);
    CHECK_THROWS_AS(cfg.patched({{"limits", json::object{{"request_bytes", 64ull * 1024 * 1024 + 1}}}}), Error);
}
TEST_CASE("model alias targets accept thinking suffixes and the MODEL_MAPPING environment form", "[config][admin][thinking-suffix]") {
    CompatibilityEnvironment environment("AIS2API_MODEL_ALIASES");
    AdminDirectory dir;
    auto cfg = Config::load(dir.path / "config.json");
    auto patched = cfg.patched({{"model_aliases", json::object{{"fast", "gemini-4-argon(low)"},
                                                               {"deep", "models/gemini-4-hydrogen-search(8192)"}}}});
    CHECK(patched.model_aliases.at("fast") == "gemini-4-argon(low)");
    for (const auto* bad : {"gemini-4-argon(banana)", "two words", "gemini)", "(low)", "a/b"})
        CHECK_THROWS_AS(cfg.patched({{"model_aliases", json::object{{"x", bad}}}}), Error);

    environment.set(" fast : gemini-4-argon(low) , deep:gemini-4-hydrogen,fast:gemini-ignored ,, a:b:gemini-x ");
    CHECK(Config::load(cfg.config_file).model_aliases ==
          json::object{{"fast", "gemini-4-argon(low)"}, {"deep", "gemini-4-hydrogen"}, {"a:b", "gemini-x"}});
    environment.set(R"j( {"json": "gemini-4-neon(max)"})j");
    CHECK(Config::load(cfg.config_file).model_aliases == json::object{{"json", "gemini-4-neon(max)"}});
    for (const auto* bad : {"fast", "fast:", ":gemini-x", "fast:gemini(banana)", "{not json"}) {
        environment.set(bad);
        CHECK_THROWS_AS(Config::load(cfg.config_file), Error);
    }
}
TEST_CASE("response_header_seconds defaults, persists, validates, overrides via env and hot-reloads without restart",
          "[config][admin][response-header-timeout]") {
    CompatibilityEnvironment environment("AIS2API_RESPONSE_HEADER_SECONDS");
    AdminDirectory dir;
    auto cfg = Config::load(dir.path / "config.json");
    CHECK(Config{}.limits.response_header_seconds == 120);
    CHECK(cfg.limits.response_header_seconds == 120);
    CHECK(cfg.to_json().at("limits").at("response_header_seconds") == 120);

    auto updated = cfg.patched({{"limits", json::object{{"response_header_seconds", 180}}}});
    CHECK(updated.limits.response_header_seconds == 180);
    CHECK_FALSE(restart_required(cfg, updated));
    updated.save();
    CHECK(Config::load(cfg.config_file).limits.response_header_seconds == 180);
    CHECK(json::parse(read_file(cfg.config_file)).at("limits").at("response_header_seconds") == 180);

    for (unsigned valid : {1u, 4294967295u}) {
        const auto patched = cfg.patched({{"limits", json::object{{"response_header_seconds", valid}}}});
        CHECK(patched.limits.response_header_seconds == valid);
    }
    for (const auto& invalid : json::array{0, -1, 4294967296LL, true, "120", nullptr, 1.5})
        CHECK_THROWS_AS(cfg.patched({{"limits", json::object{{"response_header_seconds", invalid}}}}), Error);

    Config direct = cfg;
    direct.limits.response_header_seconds = 0;
    CHECK_THROWS_AS(direct.validate(), Error);

    environment.set("45");
    CHECK(Config::load(cfg.config_file).limits.response_header_seconds == 45);
    CHECK(Config::load(cfg.config_file, {{"limits", json::object{{"response_header_seconds", 90}}}})
              .limits.response_header_seconds == 90);
    environment.set("0");
    CHECK_THROWS_AS(Config::load(cfg.config_file), Error);
    environment.set("");

    const auto root = fs::path(AIS2API_SOURCE_DIR);
    const auto config_schema = json::parse(read_file(root / "schemas" / "config.schema.json", 1 << 20));
    const auto& schema_field =
        config_schema.at("properties").at("limits").at("properties").at("response_header_seconds").as_object();
    CHECK(schema_field.at("type") == "integer");
    CHECK(schema_field.at("minimum") == 1);
    CHECK(schema_field.at("maximum") == 4294967295LL);
    CHECK(schema_field.at("default") == 120);

    const auto openapi = json::parse(read_file(root / "schemas" / "management.openapi.json", 2 << 20));
    const auto& openapi_field = openapi.at("components")
                                    .at("schemas")
                                    .at("ConfigPatch")
                                    .at("properties")
                                    .at("limits")
                                    .at("properties")
                                    .at("response_header_seconds")
                                    .as_object();
    CHECK(openapi_field.at("type") == "integer");
    CHECK(openapi_field.at("minimum") == 1);
    CHECK(openapi_field.at("maximum") == 4294967295LL);
    CHECK(openapi_field.at("default") == 120);
}

TEST_CASE("cooldown config defaults, partial PATCH, env precedence, validation, and hot-reload",
          "[config][admin][cooldown]") {
    CompatibilityEnvironment json_env("AIS2API_COOLDOWN");
    CompatibilityEnvironment enabled_env("AIS2API_COOLDOWN_ENABLED");
    CompatibilityEnvironment model_env("AIS2API_COOLDOWN_MODEL_SECONDS");
    CompatibilityEnvironment probe_env("AIS2API_COOLDOWN_PROBE_INTERVAL_SECONDS");
    AdminDirectory dir;
    auto cfg = Config::load(dir.path / "config.json");

    // Defaults
    CHECK(cfg.cooldown.enabled == true);
    CHECK(cfg.cooldown.rate_limit_minute_seconds == 60);
    CHECK(cfg.cooldown.rate_limit_model_seconds == 20);
    CHECK(cfg.cooldown.rate_limit_day_seconds == 60);
    CHECK(cfg.cooldown.daily_reset_cooldown_enabled == true);
    CHECK(cfg.cooldown.permission_seconds == 300);
    CHECK(cfg.cooldown.auth_seconds == 300);
    CHECK(cfg.cooldown.respect_retry_after == true);
    CHECK(cfg.cooldown.probe_interval_seconds == 20);
    CHECK(cfg.cooldown.congestion_window_seconds == 30);

    // Recursive partial PATCH & hot-reload (restart_required == false)
    auto patched = cfg.patched({{"cooldown", json::object{{"enabled", false}, {"rate_limit_model_seconds", 45}}}});
    CHECK(patched.cooldown.enabled == false);
    CHECK(patched.cooldown.rate_limit_model_seconds == 45);
    CHECK(patched.cooldown.rate_limit_minute_seconds == 60);
    CHECK(patched.cooldown.congestion_window_seconds == 30);
    CHECK_FALSE(restart_required(cfg, patched));
    patched.save();
    auto reloaded = Config::load(cfg.config_file);
    CHECK(reloaded.cooldown.enabled == false);
    CHECK(reloaded.cooldown.rate_limit_model_seconds == 45);

    // Zero values are accepted for all cooldown numeric fields.
    auto zeros = cfg.patched({{"cooldown", json::object{{"rate_limit_minute_seconds", 0},
                                                        {"rate_limit_model_seconds", 0},
                                                        {"rate_limit_day_seconds", 0},
                                                        {"permission_seconds", 0},
                                                        {"auth_seconds", 0},
                                                        {"probe_interval_seconds", 0},
                                                        {"congestion_window_seconds", 0}}}});
    CHECK(zeros.cooldown.rate_limit_model_seconds == 0);
    CHECK(zeros.cooldown.probe_interval_seconds == 0);
    CHECK(zeros.cooldown.congestion_window_seconds == 0);

    // Invalid types / ranges / unknown keys are rejected.
    CHECK_THROWS_AS(cfg.patched({{"cooldown", json::object{{"unknown_field", 1}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"cooldown", json::object{{"enabled", "yes"}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"cooldown", json::object{{"rate_limit_model_seconds", 86401}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"cooldown", json::object{{"probe_interval_seconds", 3601}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"cooldown", json::object{{"congestion_window_seconds", 301}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"cooldown", json::object{{"auth_seconds", -1}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"cooldown", "bad"}}), Error);

    // Environment precedence: AIS2API_COOLDOWN JSON overridden by individual scalar env vars.
    const std::string cd_json =
        R"({"enabled":false,"rate_limit_model_seconds":50,"probe_interval_seconds":10})";
    json_env.set(cd_json.c_str());
    enabled_env.set("true");
    model_env.set("12");
    probe_env.set("35");
    auto from_env = Config::load(cfg.config_file);
    CHECK(from_env.cooldown.enabled == true);
    CHECK(from_env.cooldown.rate_limit_model_seconds == 12);
    CHECK(from_env.cooldown.probe_interval_seconds == 35);
}

TEST_CASE("Config::patched and Config::validate reject redacted proxy credentials", "[config][admin][proxy]") {
    AdminDirectory dir;
    auto cfg = Config::load(dir.path / "config.json");

    for (const auto *bad_proxy : {"http://***@127.0.0.1:7890",
                                  "https://***@proxy.example:8443/path",
                                  "socks5://***@127.0.0.1:1080",
                                  "***@127.0.0.1:7890",
                                  "  http://***@127.0.0.1:7890  "}) {
        try {
            (void)cfg.patched({{"proxy", bad_proxy}});
            FAIL("Expected redacted proxy credentials to be rejected");
        } catch (const Error &error) {
            CHECK(error.status == 400);
            CHECK(error.code == "invalid_config");
        }
        Config direct = cfg;
        direct.proxy = bad_proxy;
        CHECK_THROWS_AS(direct.validate(), Error);
    }

    for (const auto *good_proxy : {"",
                                   "http://127.0.0.1:7890",
                                   "http://user:pass@127.0.0.1:7890",
                                   "socks5://user:pass@127.0.0.1:1080"}) {
        CHECK_NOTHROW(cfg.patched({{"proxy", good_proxy}}));
    }
}

TEST_CASE("restart_required flags only the 7 startup fields and hot-reloads upgraded limits and Batch D knobs",
          "[config][admin][hot-reload]") {
    AdminDirectory dir;
    auto cfg = Config::load(dir.path / "config.json");
    cfg.save();

    // Hot-reloadable: upgraded 4 limits + all new Batch D1/D2 knobs.
    const auto hot = cfg.patched({
        {"default_account_backend", "camoufox"},
        {"api_origins", json::array{"https://client.example.com", "*"}},
        {"expose_search_variants", false},
        {"default_safety_threshold", "BLOCK_ONLY_HIGH"},
        {"backend_failover_seconds", 0},
        {"downloads", json::object{{"github_mirror", "https://mirror.example.com/gh"}}},
        {"catalogs", json::object{{"pricing_url", ""}, {"quota_url", "http://127.0.0.1:8080/q.json"}}},
        {"limits", json::object{
            {"generation_seconds", 600},
            {"stream_idle_seconds", 120},
            {"object_bytes", 128 * 1024 * 1024},
            {"relay_bytes", 2 * 1024 * 1024},
            {"max_connections", 64},
            {"http_read_seconds", 45},
            {"admission_memory_bytes", 128 * 1024 * 1024},
            {"tool_registry_size", 512},
            {"max_continuation_retries", 0},
        }},
        {"cooldown", json::object{{"terms_seconds", 0}}},
    });
    CHECK_FALSE(restart_required(cfg, hot));

    // Exactly 7 startup-only fields trigger restart_required.
    CHECK(restart_required(cfg, cfg.patched({{"bind", "0.0.0.0"}})));
    CHECK(restart_required(cfg, cfg.patched({{"port", 18452}})));
    CHECK(restart_required(cfg, cfg.patched({{"data_dir", (dir.path / "other-data").string()}})));
    CHECK(restart_required(cfg, cfg.patched({{"browser_executable", (dir.path / "fx").string()}})));
    CHECK(restart_required(cfg, cfg.patched({{"proxy", "http://127.0.0.1:7890"}})));
    CHECK(restart_required(cfg, cfg.patched({{"browser_proxy_relay", true}})));
    CHECK(restart_required(cfg, cfg.patched({{"headless", false}})));
}

TEST_CASE("Batch D config knobs validate bounds, URLs, model_defaults, and env overrides",
          "[config][admin][batch-d]") {
    AdminDirectory dir;
    auto cfg = Config::load(dir.path / "config.json");
    cfg.save();

    // api_origins accepts "*" and exact HTTP(S) origins, rejects paths/credentials/wildcards.
    CHECK_NOTHROW(cfg.patched({{"api_origins", json::array{"*", "https://app.example.com", "http://127.0.0.1:3000"}}}));
    for (const auto &bad : json::array{"https://app.example.com/", "https://*.example.com", "ftp://a.com", 42})
        CHECK_THROWS_AS(cfg.patched({{"api_origins", json::array{bad}}}), Error);

    // default_safety_threshold enum.
    for (const auto *ok : {"OFF", "BLOCK_NONE", "BLOCK_ONLY_HIGH", "BLOCK_MEDIUM_AND_ABOVE", "BLOCK_LOW_AND_ABOVE", "UNSET"})
        CHECK_NOTHROW(cfg.patched({{"default_safety_threshold", ok}}));
    CHECK_THROWS_AS(cfg.patched({{"default_safety_threshold", "INVALID"}}), Error);

    // backend_failover_seconds bounds 0..604800.
    CHECK_NOTHROW(cfg.patched({{"backend_failover_seconds", 0}}));
    CHECK_NOTHROW(cfg.patched({{"backend_failover_seconds", 604800}}));
    CHECK_THROWS_AS(cfg.patched({{"backend_failover_seconds", 604801}}), Error);

    // downloads.github_mirror & catalogs.* URL validation + recursive merge.
    auto mirrored = cfg.patched({{"downloads", json::object{{"github_mirror", "http://127.0.0.1:8080/gh/{url}"}}}});
    CHECK(mirrored.downloads.github_mirror == "http://127.0.0.1:8080/gh/{url}");
    CHECK(rewrite_github_url("https://github.com/org/repo/releases/a.zip", "https://mirror.example.com") ==
          "https://mirror.example.com/https://github.com/org/repo/releases/a.zip");
    CHECK(rewrite_github_url("https://raw.githubusercontent.com/a/b/c.json", "http://127.0.0.1:8080/fetch/{url}") ==
          "http://127.0.0.1:8080/fetch/https://raw.githubusercontent.com/a/b/c.json");
    CHECK(rewrite_github_url("https://example.com/other.json", "https://mirror.example.com") ==
          "https://example.com/other.json");
    CHECK(is_local_http_url("http://127.0.0.1:8080/a"));
    CHECK(is_local_http_url("http://localhost:9000/a"));
    CHECK(is_local_http_url("http://192.168.1.10/a"));
    CHECK_FALSE(is_local_http_url("http://example.com/a"));
    CHECK_FALSE(is_local_http_url("https://127.0.0.1:8080/a"));
    for (const auto *bad_mirror : {"http://example.com/mirror", "https://user:pass@mirror.example.com",
                                   "https://mirror.example.com?x=1", "https://mirror.example.com#frag",
                                   "ftp://mirror.example.com"})
        CHECK_THROWS_AS(cfg.patched({{"downloads", json::object{{"github_mirror", bad_mirror}}}}), Error);

    // catalogs recursive partial patch + offline empty URL.
    auto offline_pricing = cfg.patched({{"catalogs", json::object{{"pricing_url", ""}}}});
    CHECK(offline_pricing.catalogs.pricing_url.empty());
    CHECK(offline_pricing.catalogs.quota_url == std::string(default_quota_catalog_url));
    CHECK_THROWS_AS(cfg.patched({{"catalogs", json::object{{"pricing_url", "http://example.com/p.json"}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"catalogs", json::object{{"quota_url", "https://u:p@example.com/q.json"}}}}), Error);

    // limits & cooldown new bounds (including admission_memory_bytes >= request_bytes).
    CHECK_THROWS_AS(cfg.patched({{"limits", json::object{{"max_connections", 0}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"limits", json::object{{"max_connections", 1025}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"limits", json::object{{"http_read_seconds", 0}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"limits", json::object{{"http_read_seconds", 3601}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"limits", json::object{{"admission_memory_bytes", 1048575}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"limits", json::object{{"request_bytes", 16 * 1024 * 1024},
                                                         {"admission_memory_bytes", 8 * 1024 * 1024}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"limits", json::object{{"tool_registry_size", 63}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"limits", json::object{{"tool_registry_size", 65537}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"cooldown", json::object{{"terms_seconds", 86401}}}}), Error);

    // model_defaults validation: accepts "*", valid model ids, snake_case; rejects unknown top-level keys/types.
    CHECK_NOTHROW(cfg.patched({{"model_defaults", json::object{
        {"*", json::object{{"generation_config", json::object{{"temperature", 0.5}}}}},
        {"gemini-2.5-flash", json::object{{"safetySettings", json::array{}}}},
    }}}));
    CHECK_THROWS_AS(cfg.patched({{"model_defaults", json::object{{"", json::object{}}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"model_defaults", json::object{{"*", 123}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"model_defaults", json::object{{"gemini-2.5-flash", json::object{{"unknownKey", 1}}}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"model_defaults", json::object{{"gemini-2.5-flash", json::object{{"generationConfig", "bad"}}}}}}), Error);

    // Missing env vars newly wired in Config::load().
    CompatibilityEnvironment env_api("AIS2API_API_KEY");
    CompatibilityEnvironment env_ck("AIS2API_COOKIE_IMPORT_KEY");
    CompatibilityEnvironment env_cma("AIS2API_COOKIE_IMPORT_MAX_ACCOUNTS");
    CompatibilityEnvironment env_ct("AIS2API_COOKIE_IMPORT_TIMEOUT_SECONDS");
    CompatibilityEnvironment env_ao("AIS2API_API_ORIGINS");
    CompatibilityEnvironment env_esv("AIS2API_EXPOSE_SEARCH_VARIANTS");
    CompatibilityEnvironment env_dst("AIS2API_DEFAULT_SAFETY_THRESHOLD");
    CompatibilityEnvironment env_bf("AIS2API_BACKEND_FAILOVER_SECONDS");
    CompatibilityEnvironment env_gm("AIS2API_GITHUB_MIRROR");
    CompatibilityEnvironment env_pu("AIS2API_PRICING_URL");
    CompatibilityEnvironment env_qu("AIS2API_QUOTA_URL");
    CompatibilityEnvironment env_mc("AIS2API_MAX_CONNECTIONS");
    CompatibilityEnvironment env_hr("AIS2API_HTTP_READ_SECONDS");
    CompatibilityEnvironment env_am("AIS2API_ADMISSION_MEMORY_BYTES");
    CompatibilityEnvironment env_tr("AIS2API_TOOL_REGISTRY_SIZE");
    CompatibilityEnvironment env_ts("AIS2API_COOLDOWN_TERMS_SECONDS");
    env_api.set("env-api-key");
    env_ck.set("env-import-key");
    env_cma.set("12");
    env_ct.set("90");
    env_ao.set(R"(["https://web.example.com"])");
    env_esv.set("false");
    env_dst.set("UNSET");
    env_bf.set("1200");
    env_gm.set("https://mirror.example.com");
    env_pu.set("https://mirror.example.com/pricing.json");
    env_qu.set("http://127.0.0.1:9000/quota.json");
    env_mc.set("48");
    env_hr.set("15");
    env_am.set("134217728");
    env_tr.set("256");
    env_ts.set("900");
    const auto loaded = Config::load(cfg.config_file);
    CHECK(loaded.api_key == "env-api-key");
    CHECK(loaded.cookie_import_key == "env-import-key");
    CHECK(loaded.cookie_import_max_accounts == 12);
    CHECK(loaded.cookie_import_timeout_seconds == 90);
    CHECK(loaded.api_origins == json::array{"https://web.example.com"});
    CHECK_FALSE(loaded.expose_search_variants);
    CHECK(loaded.default_safety_threshold == "UNSET");
    CHECK(loaded.backend_failover_seconds == 1200);
    CHECK(loaded.downloads.github_mirror == "https://mirror.example.com");
    CHECK(loaded.catalogs.pricing_url == "https://mirror.example.com/pricing.json");
    CHECK(loaded.catalogs.quota_url == "http://127.0.0.1:9000/quota.json");
    CHECK(loaded.limits.max_connections == 48);
    CHECK(loaded.limits.http_read_seconds == 15);
    CHECK(loaded.limits.admission_memory_bytes == 134217728);
    CHECK(loaded.limits.tool_registry_size == 256);
    CHECK(loaded.cooldown.terms_seconds == 900);
}

TEST_CASE("proxy_pool defaults, legacy load, validation, hot-reload, credential preservation, and env overrides",
          "[config][admin][proxy-pool]") {
    AdminDirectory dir;
    const auto cfg_path = dir.path / "config.json";

    // 1. Defaults (strict failover policy by default) & exact 8 JSON keys.
    const Config defaults;
    CHECK_FALSE(defaults.proxy_pool.enabled);
    CHECK(defaults.proxy_pool.failover_policy == "strict");
    CHECK(defaults.proxy_pool.health_check_interval_seconds == 300);
    CHECK(defaults.proxy_pool.health_check_timeout_seconds == 10);
    CHECK(defaults.proxy_pool.health_check_url == "https://www.gstatic.com/generate_204");
    CHECK(defaults.proxy_pool.failure_threshold == 3);
    CHECK(defaults.proxy_pool.recovery_seconds == 300);
    CHECK(defaults.proxy_pool.proxies.empty());

    const auto defaults_json = defaults.to_json();
    REQUIRE(defaults_json.contains("proxy_pool"));
    const auto &pp_json = defaults_json.at("proxy_pool").as_object();
    CHECK(pp_json.size() == 8);
    CHECK(pp_json.at("enabled") == false);
    CHECK(pp_json.at("failover_policy") == "strict");
    CHECK(pp_json.at("health_check_interval_seconds") == 300);
    CHECK(pp_json.at("health_check_timeout_seconds") == 10);
    CHECK(pp_json.at("health_check_url") == "https://www.gstatic.com/generate_204");
    CHECK(pp_json.at("failure_threshold") == 3);
    CHECK(pp_json.at("recovery_seconds") == 300);
    CHECK(pp_json.at("proxies").as_array().empty());

    // 2. Loading a legacy config file without "proxy_pool" applies defaults cleanly.
    auto legacy_obj = Config::load(cfg_path).to_json(true);
    legacy_obj.erase("proxy_pool");
    atomic_write(cfg_path, json::serialize(legacy_obj), true);
    auto cfg = Config::load(cfg_path);
    CHECK_FALSE(cfg.proxy_pool.enabled);
    CHECK(cfg.proxy_pool.failover_policy == "strict");
    CHECK(cfg.proxy_pool.proxies.empty());

    // 3. Patching, persistence round-trip, and hot-reload (restart_required == false).
    auto pooled = cfg.patched({
        {"proxy_pool",
         json::object{
             {"enabled", true},
             {"failover_policy", "sticky_failover"},
             {"health_check_interval_seconds", 0},
             {"health_check_timeout_seconds", 15},
             {"health_check_url", "http://127.0.0.1:8080/hc?v=1"},
             {"failure_threshold", 5},
             {"recovery_seconds", 120},
             {"proxies",
              json::array{
                  json::object{{"id", "jp-1"},
                               {"name", "Japan 1"},
                               {"url", "http://user1:secret1@proxy1.example.com:8080"},
                               {"enabled", true},
                               {"relay", true}},
                  json::object{{"id", "us-ipv6"},
                               {"url", "socks5h://u2:p2@[2001:db8::1]:1080"},
                               {"relay", nullptr}},
                  json::object{{"id", "direct-https"},
                               {"name", "HTTPS Proxy"},
                               {"url", "https://proxy3.example.com:8443"},
                               {"enabled", false},
                               {"relay", false}},
              }},
         }},
    });
    CHECK_FALSE(restart_required(cfg, pooled));
    CHECK(pooled.proxy_pool.enabled);
    CHECK(pooled.proxy_pool.failover_policy == "sticky_failover");
    CHECK(pooled.proxy_pool.health_check_interval_seconds == 0);
    CHECK(pooled.proxy_pool.health_check_timeout_seconds == 15);
    CHECK(pooled.proxy_pool.health_check_url == "http://127.0.0.1:8080/hc?v=1");
    CHECK(pooled.proxy_pool.failure_threshold == 5);
    CHECK(pooled.proxy_pool.recovery_seconds == 120);
    REQUIRE(pooled.proxy_pool.proxies.size() == 3);
    CHECK(pooled.proxy_pool.proxies[0].id == "jp-1");
    CHECK(pooled.proxy_pool.proxies[0].name == "Japan 1");
    CHECK(pooled.proxy_pool.proxies[0].url == "http://user1:secret1@proxy1.example.com:8080");
    CHECK(pooled.proxy_pool.proxies[0].enabled);
    CHECK(pooled.proxy_pool.proxies[0].relay == std::optional<bool>(true));
    CHECK(pooled.proxy_pool.proxies[1].id == "us-ipv6");
    CHECK(pooled.proxy_pool.proxies[1].name.empty());
    CHECK(pooled.proxy_pool.proxies[1].enabled);
    CHECK_FALSE(pooled.proxy_pool.proxies[1].relay.has_value());
    CHECK(pooled.proxy_pool.proxies[2].relay == std::optional<bool>(false));
    CHECK_FALSE(pooled.proxy_pool.proxies[2].enabled);

    pooled.save();
    const auto reloaded = Config::load(cfg_path);
    CHECK(reloaded.proxy_pool.enabled);
    CHECK(reloaded.proxy_pool.failover_policy == "sticky_failover");
    REQUIRE(reloaded.proxy_pool.proxies.size() == 3);
    CHECK(reloaded.proxy_pool.proxies[0].url == "http://user1:secret1@proxy1.example.com:8080");
    CHECK(reloaded.proxy_pool.proxies[1].url == "socks5h://u2:p2@[2001:db8::1]:1080");

    // Partial scalar patch merges recursively without dropping existing proxies.
    const auto partial = pooled.patched({{"proxy_pool", json::object{{"recovery_seconds", 600}}}});
    CHECK(partial.proxy_pool.recovery_seconds == 600);
    CHECK(partial.proxy_pool.failover_policy == "sticky_failover");
    CHECK(partial.proxy_pool.proxies.size() == 3);
    CHECK_FALSE(restart_required(pooled, partial));

    // 4. Redacted credential preservation vs rejection on mismatch.
    const auto preserved = pooled.patched({
        {"proxy_pool",
         json::object{
             {"proxies",
              json::array{
                  json::object{{"id", "jp-1"},
                               {"name", "Japan Renamed"},
                               {"url", "  http://***@proxy1.example.com:8080  "},
                               {"enabled", false},
                               {"relay", true}},
                  json::object{{"id", "us-ipv6"},
                               {"name", "US IPv6"},
                               {"url", "socks5h://***@[2001:db8::1]:1080"},
                               {"enabled", true},
                               {"relay", nullptr}},
              }},
         }},
    });
    REQUIRE(preserved.proxy_pool.proxies.size() == 2);
    CHECK(preserved.proxy_pool.proxies[0].name == "Japan Renamed");
    CHECK_FALSE(preserved.proxy_pool.proxies[0].enabled);
    CHECK(preserved.proxy_pool.proxies[0].url == "http://user1:secret1@proxy1.example.com:8080");
    CHECK(preserved.proxy_pool.proxies[1].url == "socks5h://u2:p2@[2001:db8::1]:1080");

    // Mismatched host/port with redacted credentials must be rejected.
    try {
        (void)pooled.patched({
            {"proxy_pool",
             json::object{
                 {"proxies",
                  json::array{json::object{{"id", "jp-1"}, {"url", "http://***@other.example.com:8080"}}}},
             }},
        });
        FAIL("Expected mismatched redacted proxy URL to be rejected");
    } catch (const Error &err) {
        CHECK(err.status == 400);
        CHECK(err.code == "invalid_config");
    }
    // New proxy ID with redacted credentials must be rejected.
    CHECK_THROWS_AS(
        pooled.patched({
            {"proxy_pool",
             json::object{
                 {"proxies",
                  json::array{json::object{{"id", "brand-new"}, {"url", "http://***@proxy1.example.com:8080"}}}},
             }},
        }),
        Error);
    // Existing credential-less entry patched with redacted credentials must be rejected.
    CHECK_THROWS_AS(
        pooled.patched({
            {"proxy_pool",
             json::object{
                 {"proxies",
                  json::array{json::object{{"id", "direct-https"},
                                           {"url", "https://***@proxy3.example.com:8443"},
                                           {"relay", false}}}},
             }},
        }),
        Error);
    // Direct validate() also rejects redacted credentials in proxy_pool.proxies.
    Config direct_redacted = cfg;
    direct_redacted.proxy_pool.proxies.push_back(
        ProxyPoolEntry{"jp-1", "JP", "http://***@proxy1.example.com:8080", true, std::nullopt});
    CHECK_THROWS_AS(direct_redacted.validate(), Error);

    // 5. Validation bounds, duplicate/reserved IDs, invalid URLs, and relay compatibility.
    CHECK_THROWS_AS(cfg.patched({{"proxy_pool", json::object{{"failover_policy", "round_robin"}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"proxy_pool", json::object{{"failover_policy", ""}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"proxy_pool", json::object{{"health_check_interval_seconds", 29}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"proxy_pool", json::object{{"health_check_interval_seconds", 86401}}}}), Error);
    CHECK_NOTHROW(cfg.patched({{"proxy_pool", json::object{{"health_check_interval_seconds", 30}}}}));
    CHECK_NOTHROW(cfg.patched({{"proxy_pool", json::object{{"health_check_interval_seconds", 86400}}}}));
    CHECK_THROWS_AS(cfg.patched({{"proxy_pool", json::object{{"health_check_timeout_seconds", 0}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"proxy_pool", json::object{{"health_check_timeout_seconds", 61}}}}), Error);
    CHECK_NOTHROW(cfg.patched({{"proxy_pool", json::object{{"health_check_timeout_seconds", 1}}}}));
    CHECK_NOTHROW(cfg.patched({{"proxy_pool", json::object{{"health_check_timeout_seconds", 60}}}}));
    for (const auto *bad_hc : {"", "http://example.com/hc", "https://u:p@example.com/hc",
                               "https://example.com/hc#frag", "ftp://example.com/hc"})
        CHECK_THROWS_AS(cfg.patched({{"proxy_pool", json::object{{"health_check_url", bad_hc}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"proxy_pool", json::object{{"failure_threshold", 0}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"proxy_pool", json::object{{"failure_threshold", 21}}}}), Error);
    CHECK_NOTHROW(cfg.patched({{"proxy_pool", json::object{{"failure_threshold", 1}}}}));
    CHECK_NOTHROW(cfg.patched({{"proxy_pool", json::object{{"failure_threshold", 20}}}}));
    CHECK_THROWS_AS(cfg.patched({{"proxy_pool", json::object{{"recovery_seconds", 9}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"proxy_pool", json::object{{"recovery_seconds", 86401}}}}), Error);
    CHECK_NOTHROW(cfg.patched({{"proxy_pool", json::object{{"recovery_seconds", 10}}}}));
    CHECK_NOTHROW(cfg.patched({{"proxy_pool", json::object{{"recovery_seconds", 86400}}}}));
    CHECK_THROWS_AS(cfg.patched({{"proxy_pool", json::object{{"unknown_field", 1}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"proxy_pool", "bad"}}), Error);

    // Duplicate ID, reserved IDs, invalid IDs, overlong name, empty/invalid URL, unknown entry key.
    CHECK_THROWS_AS(
        cfg.patched({{"proxy_pool",
                      json::object{{"proxies",
                                    json::array{json::object{{"id", "dup"}, {"url", "http://127.0.0.1:8080"}},
                                                json::object{{"id", "dup"}, {"url", "http://127.0.0.1:8081"}}}}}}}),
        Error);
    for (const auto *bad_id : {"", "auto", "AUTO", "direct", "DIRECT", "global", "Global", "bad/id", "bad id"})
        CHECK_THROWS_AS(
            cfg.patched({{"proxy_pool",
                          json::object{{"proxies",
                                        json::array{json::object{{"id", bad_id}, {"url", "http://127.0.0.1:8080"}}}}}}}),
            Error);
    CHECK_THROWS_AS(
        cfg.patched({{"proxy_pool",
                      json::object{{"proxies",
                                    json::array{json::object{{"id", "p1"},
                                                             {"name", std::string(129, 'n')},
                                                             {"url", "http://127.0.0.1:8080"}}}}}}}),
        Error);
    CHECK_NOTHROW(
        cfg.patched({{"proxy_pool",
                      json::object{{"proxies",
                                    json::array{json::object{{"id", "p1"},
                                                             {"name", std::string(128, 'n')},
                                                             {"url", "http://127.0.0.1:8080"}}}}}}}));
    for (const auto *bad_url : {"", "ftp://proxy.example:21", "http=a:80;https=b:80", "http://proxy:99999"})
        CHECK_THROWS_AS(
            cfg.patched({{"proxy_pool",
                          json::object{{"proxies",
                                        json::array{json::object{{"id", "p1"}, {"url", bad_url}}}}}}}),
            Error);
    CHECK_THROWS_AS(
        cfg.patched({{"proxy_pool",
                      json::object{{"proxies",
                                    json::array{json::object{{"id", "p1"},
                                                             {"url", "http://127.0.0.1:8080"},
                                                             {"extra", true}}}}}}}),
        Error);

    // Relay compatibility: explicit relay=true rejects https/socks4; null inherits browser_proxy_relay.
    CHECK_THROWS_AS(
        cfg.patched({{"proxy_pool",
                      json::object{{"proxies",
                                    json::array{json::object{{"id", "p1"},
                                                             {"url", "socks4://proxy.example:1080"},
                                                             {"relay", true}}}}}}}),
        Error);
    CHECK_THROWS_AS(
        cfg.patched({{"proxy_pool",
                      json::object{{"proxies",
                                    json::array{json::object{{"id", "p1"},
                                                             {"url", "https://proxy.example:443"},
                                                             {"relay", true}}}}}}}),
        Error);
    CHECK_THROWS_AS(
        cfg.patched({{"browser_proxy_relay", true},
                     {"proxy_pool",
                      json::object{{"proxies",
                                    json::array{json::object{{"id", "p1"},
                                                             {"url", "socks4://proxy.example:1080"},
                                                             {"relay", nullptr}}}}}}}),
        Error);
    CHECK_NOTHROW(
        cfg.patched({{"browser_proxy_relay", true},
                     {"proxy_pool",
                      json::object{{"proxies",
                                    json::array{json::object{{"id", "p1"},
                                                             {"url", "socks4://proxy.example:1080"},
                                                             {"relay", false}}}}}}}));

    // Disabled incompatible entry with relay:null does NOT block enabling global browser_proxy_relay;
    // enabling it rejects with error referencing the entry id without leaking credentials/URL.
    CHECK_NOTHROW(
        cfg.patched({{"browser_proxy_relay", true},
                     {"proxy_pool",
                      json::object{{"proxies",
                                    json::array{json::object{{"id", "disabled-https"},
                                                             {"url", "https://u_secret:p_secret@proxy.example:443"},
                                                             {"enabled", false},
                                                             {"relay", nullptr}}}}}}}));
    try {
        (void)cfg.patched({{"browser_proxy_relay", true},
                           {"proxy_pool",
                            json::object{{"proxies",
                                          json::array{json::object{{"id", "enabled-https"},
                                                                   {"url", "https://u_secret:p_secret@proxy.example:443"},
                                                                   {"enabled", true},
                                                                   {"relay", nullptr}}}}}}});
        FAIL("Expected enabled https proxy with inherited relay to fail");
    } catch (const Error &err) {
        CHECK(err.status == 400);
        CHECK(err.code == "invalid_config");
        const std::string msg = err.what();
        CHECK(msg.find("enabled-https") != std::string::npos);
        CHECK(msg.find("u_secret") == std::string::npos);
        CHECK(msg.find("p_secret") == std::string::npos);
        CHECK(msg.find("proxy.example") == std::string::npos);
    }
    try {
        (void)cfg.patched({{"proxy_pool",
                            json::object{{"proxies",
                                          json::array{json::object{{"id", "bad-url-node"},
                                                                   {"url", "ftp://u_secret:p_secret@proxy.example:21"}}}}}}});
        FAIL("Expected invalid proxy URL to fail with entry id");
    } catch (const Error &err) {
        CHECK(err.status == 400);
        const std::string msg = err.what();
        CHECK(msg.find("bad-url-node") != std::string::npos);
        CHECK(msg.find("u_secret") == std::string::npos);
        CHECK(msg.find("p_secret") == std::string::npos);
    }

    // Management config.show redacts proxy_pool.proxies[].url via redact_proxy_url
    // and the redacted payload round-trips cleanly back into Config::patched().
    {
        Store store(dir.path / "data");
        auto shown = manage(store, pooled, {{"command", "config.show"}});
        const std::string serialized = json::serialize(shown);
        CHECK(serialized.find("secret1") == std::string::npos);
        CHECK(serialized.find("user1") == std::string::npos);
        CHECK(serialized.find("u2:p2") == std::string::npos);
        const auto &shown_proxies =
            shown.at("config").as_object().at("proxy_pool").as_object().at("proxies").as_array();
        REQUIRE(shown_proxies.size() == 3);
        CHECK(shown_proxies[0].as_object().at("url") == "http://***@proxy1.example.com:8080");
        CHECK(shown_proxies[1].as_object().at("url") == "socks5h://***@[2001:db8::1]:1080");
        CHECK(shown_proxies[2].as_object().at("url") == "https://proxy3.example.com:8443");

        const auto roundtripped =
            pooled.patched({{"proxy_pool", json::object{{"proxies", shown_proxies}}}});
        REQUIRE(roundtripped.proxy_pool.proxies.size() == 3);
        CHECK(roundtripped.proxy_pool.proxies[0].url == "http://user1:secret1@proxy1.example.com:8080");
        CHECK(roundtripped.proxy_pool.proxies[1].url == "socks5h://u2:p2@[2001:db8::1]:1080");
        CHECK(roundtripped.proxy_pool.proxies[2].url == "https://proxy3.example.com:8443");
    }

    // Max 64 entries allowed; 65 rejected.
    json::array max_entries;
    for (int i = 0; i < 64; ++i)
        max_entries.push_back(json::object{{"id", "node-" + std::to_string(i)}, {"url", "http://127.0.0.1:8080"}});
    CHECK_NOTHROW(cfg.patched({{"proxy_pool", json::object{{"proxies", max_entries}}}}));
    max_entries.push_back(json::object{{"id", "node-64"}, {"url", "http://127.0.0.1:8080"}});
    CHECK_THROWS_AS(cfg.patched({{"proxy_pool", json::object{{"proxies", max_entries}}}}), Error);

    // 6. All 7 proxy_pool environment variables in Config::load() and child_overrides().
    cfg.save();
    CompatibilityEnvironment env_en("AIS2API_PROXY_POOL_ENABLED");
    CompatibilityEnvironment env_fp("AIS2API_PROXY_POOL_FAILOVER_POLICY");
    CompatibilityEnvironment env_hc_int("AIS2API_PROXY_POOL_HEALTH_CHECK_INTERVAL_SECONDS");
    CompatibilityEnvironment env_hc_to("AIS2API_PROXY_POOL_HEALTH_CHECK_TIMEOUT_SECONDS");
    CompatibilityEnvironment env_hc_url("AIS2API_PROXY_POOL_HEALTH_CHECK_URL");
    CompatibilityEnvironment env_ft("AIS2API_PROXY_POOL_FAILURE_THRESHOLD");
    CompatibilityEnvironment env_rec("AIS2API_PROXY_POOL_RECOVERY_SECONDS");
    env_en.set("true");
    env_fp.set("sticky_failover");
    env_hc_int.set("600");
    env_hc_to.set("25");
    env_hc_url.set("https://hc.example.com/ping?ok=1");
    env_ft.set("7");
    env_rec.set("900");
    const auto from_env = Config::load(cfg_path);
    CHECK(from_env.proxy_pool.enabled);
    CHECK(from_env.proxy_pool.failover_policy == "sticky_failover");
    CHECK(from_env.proxy_pool.health_check_interval_seconds == 600);
    CHECK(from_env.proxy_pool.health_check_timeout_seconds == 25);
    CHECK(from_env.proxy_pool.health_check_url == "https://hc.example.com/ping?ok=1");
    CHECK(from_env.proxy_pool.failure_threshold == 7);
    CHECK(from_env.proxy_pool.recovery_seconds == 900);

    // Clear env vars so child_overrides compares effective against on-disk base cleanly.
    env_en.set("");
    env_fp.set("");
    env_hc_int.set("");
    env_hc_to.set("");
    env_hc_url.set("");
    env_ft.set("");
    env_rec.set("");
    const auto child_env = child_overrides(from_env);
    CHECK(child_env.at("AIS2API_PROXY_POOL_ENABLED") == "true");
    CHECK(child_env.at("AIS2API_PROXY_POOL_FAILOVER_POLICY") == "sticky_failover");
    CHECK(child_env.at("AIS2API_PROXY_POOL_HEALTH_CHECK_INTERVAL_SECONDS") == "600");
    CHECK(child_env.at("AIS2API_PROXY_POOL_HEALTH_CHECK_TIMEOUT_SECONDS") == "25");
    CHECK(child_env.at("AIS2API_PROXY_POOL_HEALTH_CHECK_URL") == "https://hc.example.com/ping?ok=1");
    CHECK(child_env.at("AIS2API_PROXY_POOL_FAILURE_THRESHOLD") == "7");
    CHECK(child_env.at("AIS2API_PROXY_POOL_RECOVERY_SECONDS") == "900");
}

TEST_CASE("logging config defaults, legacy upgrade, validation, hot-reload, and env overrides",
          "[config][logging]") {
    AdminDirectory dir;
    const auto cfg_path = dir.path / "config.json";

    // 1. Defaults match P5 specification.
    const Config defaults;
    CHECK(defaults.logging.level == "info");
    CHECK(defaults.logging.http_audit == "errors");
    CHECK(defaults.logging.rotate_mb == 8);
    CHECK(defaults.logging.keep_files == 2);
    CHECK_FALSE(defaults.logging.mirror_to_service_log);

    // 2. Legacy config without "logging" loads cleanly with defaults.
    atomic_write(cfg_path, R"({"version":1,"bind":"127.0.0.1","port":18451})", true);
    auto cfg = Config::load(cfg_path);
    CHECK(cfg.logging.level == "info");
    CHECK(cfg.logging.http_audit == "errors");
    CHECK(cfg.logging.rotate_mb == 8);
    CHECK(cfg.logging.keep_files == 2);
    CHECK_FALSE(cfg.logging.mirror_to_service_log);

    // 3. Partial patch merges recursively and never triggers restart_required().
    const auto patched = cfg.patched({{"logging", json::object{{"level", "debug"},
                                                               {"http_audit", "all"},
                                                               {"rotate_mb", 32},
                                                               {"keep_files", 5},
                                                               {"mirror_to_service_log", true}}}});
    CHECK(patched.logging.level == "debug");
    CHECK(patched.logging.http_audit == "all");
    CHECK(patched.logging.rotate_mb == 32);
    CHECK(patched.logging.keep_files == 5);
    CHECK(patched.logging.mirror_to_service_log);
    CHECK_FALSE(restart_required(cfg, patched));

    // Partial update preserves untouched logging fields.
    const auto partial = patched.patched({{"logging", json::object{{"level", "warn"}}}});
    CHECK(partial.logging.level == "warn");
    CHECK(partial.logging.http_audit == "all");
    CHECK(partial.logging.rotate_mb == 32);
    CHECK(partial.logging.keep_files == 5);
    CHECK(partial.logging.mirror_to_service_log);

    // 4. Validation rejects invalid values and unknown fields.
    CHECK_THROWS_AS(cfg.patched({{"logging", json::object{{"level", "trace"}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"logging", json::object{{"level", "INFO"}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"logging", json::object{{"http_audit", "verbose"}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"logging", json::object{{"rotate_mb", 0}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"logging", json::object{{"rotate_mb", 129}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"logging", json::object{{"keep_files", 0}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"logging", json::object{{"keep_files", 11}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"logging", json::object{{"mirror_to_service_log", "yes"}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"logging", json::object{{"unknown_field", 1}}}}), Error);
    CHECK_THROWS_AS(cfg.patched({{"logging", "debug"}}), Error);

    // 5. All 5 AIS2API_LOG_* env vars (with case-insensitive level/http_audit) and child_overrides().
    cfg.save();
    CompatibilityEnvironment env_lvl("AIS2API_LOG_LEVEL");
    CompatibilityEnvironment env_http("AIS2API_LOG_HTTP_AUDIT");
    CompatibilityEnvironment env_rot("AIS2API_LOG_ROTATE_MB");
    CompatibilityEnvironment env_keep("AIS2API_LOG_KEEP_FILES");
    CompatibilityEnvironment env_mir("AIS2API_LOG_MIRROR_TO_SERVICE_LOG");
    env_lvl.set("DEBUG");
    env_http.set("ALL");
    env_rot.set("64");
    env_keep.set("7");
    env_mir.set("true");
    const auto from_env = Config::load(cfg_path);
    CHECK(from_env.logging.level == "debug");
    CHECK(from_env.logging.http_audit == "all");
    CHECK(from_env.logging.rotate_mb == 64);
    CHECK(from_env.logging.keep_files == 7);
    CHECK(from_env.logging.mirror_to_service_log);

    // Invalid AIS2API_LOG_LEVEL throws 400 invalid_config.
    env_lvl.set("verbose");
    CHECK_THROWS_AS(Config::load(cfg_path), Error);

    // Clear env vars so child_overrides compares effective against on-disk base cleanly.
    env_lvl.set("");
    env_http.set("");
    env_rot.set("");
    env_keep.set("");
    env_mir.set("");
    const auto child_env = child_overrides(from_env);
    CHECK(child_env.at("AIS2API_LOG_LEVEL") == "debug");
    CHECK(child_env.at("AIS2API_LOG_HTTP_AUDIT") == "all");
    CHECK(child_env.at("AIS2API_LOG_ROTATE_MB") == "64");
    CHECK(child_env.at("AIS2API_LOG_KEEP_FILES") == "7");
    CHECK(child_env.at("AIS2API_LOG_MIRROR_TO_SERVICE_LOG") == "true");
}

#ifdef _WIN32
TEST_CASE("Windows atomic_write with secret=true applies protected owner-only DACL at creation",
          "[config][security]") {
    AdminDirectory dir;
    const auto secret_path = dir.path / "secret.json";
    atomic_write(secret_path, "{\"secret\":\"synthetic\"}", true);

    PACL dacl = nullptr;
    PSECURITY_DESCRIPTOR sd = nullptr;
    const DWORD rc = GetNamedSecurityInfoW(secret_path.c_str(), SE_FILE_OBJECT,
                                           DACL_SECURITY_INFORMATION, nullptr, nullptr, &dacl,
                                           nullptr, &sd);
    REQUIRE(rc == ERROR_SUCCESS);
    REQUIRE(sd != nullptr);
    REQUIRE(dacl != nullptr);
    struct SdGuard {
        PSECURITY_DESCRIPTOR ptr;
        ~SdGuard() { LocalFree(ptr); }
    } sd_guard{sd};

    SECURITY_DESCRIPTOR_CONTROL control = 0;
    DWORD revision = 0;
    REQUIRE(GetSecurityDescriptorControl(sd, &control, &revision) != 0);
    CHECK((control & SE_DACL_PROTECTED) != 0);

    ACL_SIZE_INFORMATION size_info{};
    REQUIRE(GetAclInformation(dacl, &size_info, sizeof(size_info), AclSizeInformation) != 0);
    CHECK(size_info.AceCount == 1);
}
#endif
