// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
#include "ais2api/store.hpp"
#include "ais2api/vault.hpp"
#include <catch2/catch_test_macros.hpp>
#ifdef _WIN32
#include <windows.h>
#include <aclapi.h>
#else
#include <sys/stat.h>
#endif
using namespace ais2api;
namespace {
struct AdminDirectory {
    fs::path path = fs::temp_directory_path() / ("ais2api-admin-store-" + random_hex(8));
    AdminDirectory() { fs::create_directories(path); }
    ~AdminDirectory() { std::error_code ec; fs::remove_all(path, ec); }
};
std::string add(Store& store, std::string name) {
    auto rows = store.import_accounts(json::object{{"cookies", json::array{json::object{
        {"name", "SID"}, {"value", "fixture"}, {"domain", ".google.com"},
        {"path", "/"}, {"secure", true}}}}, {"origins", json::array{}}}, name);
    return string_or(rows.front().as_object(), "id");
}
}
TEST_CASE("admin rotation advances in insertion order and preserves selection on failure") {
    AdminDirectory d;
    std::string a, b, c;
    {
        Store store(d.path);
        CHECK(store.rotation_status().at("preferred_account_id").is_null());
        CHECK_THROWS_AS(store.rotate_account(), Error);
        a = add(store, "a"); b = add(store, "b"); c = add(store, "c");
        CHECK(store.rotate_account() == a);
        store.success(c, "m"); // Explicit rotation must clear model stickiness.
        CHECK(store.rotate_account() == b);
        CHECK(store.choose("m")->id == b);
        store.failure(c, "m", "login_expired");
        CHECK(store.rotate_account() == a);
        store.failure(b, "m", "rate_limit");
        CHECK(store.rotate_account() == a);
        auto disabled = store.account(a); disabled.disabled = true; store.put_account(disabled);
        try { (void)store.rotate_account(); FAIL("rotation should fail"); }
        catch (const Error& e) { CHECK(e.status == 503); }
        CHECK(string_or(store.rotation_status(), "preferred_account_id") == a);
        CHECK(store.rotation_status().at("next_account_id").is_null());
    }
    Store reopened(d.path);
    CHECK(string_or(reopened.rotation_status(), "preferred_account_id") == a);
    reopened.clear_cooldown(b, "*");
    CHECK(reopened.rotate_account() == b);
}
TEST_CASE("admin cooldown clearing is exact and never repairs expired or disabled accounts") {
    AdminDirectory d;
    Store store(d.path);
    auto a = add(store, "a");
    store.failure(a, "m", "permission");
    store.failure(a, "m2", "permission");
    store.failure(a, "m", "rate_limit");
    store.clear_cooldown(a, "m");
    CHECK_FALSE(store.choose("m")); // Global cooldown remains.
    store.clear_cooldown(a, "*");
    CHECK(store.choose("m"));
    CHECK_FALSE(store.choose("m2"));
    try { store.clear_cooldown("missing"); FAIL("unknown account should fail"); }
    catch (const Error& e) { CHECK(e.status == 404); }
    CHECK_FALSE(store.choose("m2"));
    store.failure(a, "m", "login_expired");
    store.clear_cooldown(a);
    CHECK_FALSE(store.choose("m"));
    CHECK(store.account_status().front().as_object().at("expired").as_bool());
    auto disabled = store.account(a); disabled.disabled = true; store.put_account(disabled);
    store.clear_cooldown(a);
    CHECK(store.account(a).disabled);
    store.reset_stats();
    CHECK(store.stats().at("records").as_array().empty());
    CHECK_FALSE(store.choose("m"));
}
TEST_CASE("managed API keys expose secrets once and isolate legacy keys") {
    AdminDirectory d;
    std::string secret, id;
    {
        Store store(d.path);
        auto legacy = store.create_key("legacy");
        CHECK_FALSE(store.authenticate_managed(string_or(legacy, "secret")));
        auto created = store.create_managed_key("client");
        secret = string_or(created, "secret"); id = string_or(created, "id");
        REQUIRE(store.authenticate_managed(secret));
        CHECK(*store.authenticate_managed(secret) == id);
        CHECK_FALSE(store.authenticate(secret));
        CHECK_FALSE(store.authenticate_managed("invalid"));
        CHECK_FALSE(store.authenticate_managed(std::string(4097, 'x')));
        auto metadata = store.managed_keys();
        REQUIRE(metadata.size() == 1);
        CHECK_FALSE(metadata.front().as_object().contains("secret"));
        CHECK_FALSE(metadata.front().as_object().contains("hash"));
        store.rename_managed_key(id, "renamed");
        CHECK(string_or(store.managed_keys().front().as_object(), "name") == "renamed");
        CHECK_THROWS_AS(store.rename_managed_key("missing", "name"), Error);
        CHECK_THROWS_AS(store.revoke_managed_key("missing"), Error);
        CHECK_THROWS_AS(store.create_managed_key(std::string(201, 'x')), Error);
        CHECK_THROWS_AS(store.rename_managed_key(id, ""), Error);
    }
    Store reopened(d.path);
    CHECK(reopened.authenticate_managed(secret) == std::optional<std::string>(id));
    reopened.revoke_managed_key(id);
    CHECK_FALSE(reopened.authenticate_managed(secret));
    CHECK(reopened.managed_keys().empty());
}
TEST_CASE("account metadata updates preserve credential and authentication fields") {
    AdminDirectory d;
    Store store(d.path);
    auto id = add(store, "original");
    auto before = store.account(id);
    store.failure(id, "m", "login_expired");
    store.update_email(id, "fixture@example.invalid");
    store.update_account_metadata(id, {{"name", "renamed"}, {"disabled", true}});
    auto after = store.account(id);
    CHECK(after.storage_state == before.storage_state);
    CHECK(after.auth_user == before.auth_user);
    CHECK(after.name == "renamed");
    CHECK(after.email == "fixture@example.invalid");
    CHECK(after.disabled);
    CHECK(store.account_status().front().as_object().at("expired").as_bool());
    CHECK_THROWS_AS(store.update_email("missing", ""), Error);
    CHECK_THROWS_AS(store.update_account_metadata("missing", {{"name", "x"}}), Error);
    CHECK_THROWS_AS(store.update_account_metadata(id, {{"email", "unexpected"}}), Error);
    CHECK_THROWS_AS(store.update_account_metadata(id, {{"disabled", "false"}}), Error);
    CHECK(store.account(id).name == "renamed");
}
TEST_CASE("merge_verified_accounts clears auth and terms_required cooldowns while keeping rate limits",
          "[store][admin]") {
    AdminDirectory d;
    Store store(d.path);
    auto id = add(store, "verified");
    auto acct = store.account(id);
    acct.email = "verified@example.com";
    store.put_account(acct);

    store.failure(id, "m", "auth");
    CHECK_FALSE(store.choose("m", {}, false));
    REQUIRE(store.merge_verified_accounts({acct}).size() == 1);
    REQUIRE(store.choose("m", {}, false));

    store.failure(id, "m", "terms_required");
    CHECK_FALSE(store.choose("m", {}, false));
    REQUIRE(store.merge_verified_accounts({acct}).size() == 1);
    REQUIRE(store.choose("m", {}, false));

    store.failure(id, "m", "rate_limit");
    CHECK_FALSE(store.choose("m", {}, false));
    REQUIRE(store.merge_verified_accounts({acct}).size() == 1);
    CHECK_FALSE(store.choose("m", {}, false));
}
TEST_CASE("Store::backup preserves existing parent permissions and protects backup files",
          "[store][backup]") {
    AdminDirectory d;
    Store store(d.path / "data");
    add(store, "primary");
    const auto parent = d.path / "existing-parent";
    fs::create_directories(parent);
    const auto target = parent / "snapshot.sqlite3";
    const auto usage_target = usage_backup_path(target);
#ifdef _WIN32
    auto dacl_protected = [](const fs::path& p) {
        PSECURITY_DESCRIPTOR sd = nullptr;
        REQUIRE(GetNamedSecurityInfoW(const_cast<LPWSTR>(p.c_str()), SE_FILE_OBJECT,
                                      DACL_SECURITY_INFORMATION, nullptr, nullptr, nullptr, nullptr,
                                      &sd) == ERROR_SUCCESS);
        SECURITY_DESCRIPTOR_CONTROL control = 0;
        DWORD revision = 0;
        const bool ok = GetSecurityDescriptorControl(sd, &control, &revision) != 0;
        LocalFree(sd);
        REQUIRE(ok);
        return (control & SE_DACL_PROTECTED) != 0;
    };
    const bool parent_protected_before = dacl_protected(parent);
    store.backup(target);
    CHECK(dacl_protected(parent) == parent_protected_before);
    CHECK(dacl_protected(target));
    CHECK(dacl_protected(usage_target));
#else
    REQUIRE(::chmod(parent.c_str(), 0755) == 0);
    store.backup(target);
    struct stat st{};
    REQUIRE(::stat(parent.c_str(), &st) == 0);
    CHECK((st.st_mode & 0777) == 0755);
    REQUIRE(::stat(target.c_str(), &st) == 0);
    CHECK((st.st_mode & 0777) == 0600);
    REQUIRE(::stat(usage_target.c_str(), &st) == 0);
    CHECK((st.st_mode & 0777) == 0600);
#endif
    // Also supports creating missing nested parent directories.
    const auto nested = d.path / "missing" / "nested" / "snap.sqlite3";
    store.backup(nested);
    CHECK(fs::is_regular_file(nested));
    CHECK(fs::is_regular_file(usage_backup_path(nested)));
}

TEST_CASE("update_account_metadata manages pinned proxy_id atomically", "[store][admin][proxy-pool]") {
    AdminDirectory d;
    Store store(d.path);
    const auto id = add(store, "proxy-meta");

    // Pin a proxy_id alone.
    store.update_account_metadata(id, {{"proxy_id", "jp-1"}});
    auto binding = store.account_proxy(id);
    REQUIRE(binding.has_value());
    CHECK(binding->proxy_id == "jp-1");
    CHECK(binding->pinned);

    // Update name, disabled, and proxy_id atomically together.
    store.update_account_metadata(id, {{"name", "updated-meta"}, {"disabled", true}, {"proxy_id", "direct"}});
    const auto acct = store.account(id);
    CHECK(acct.name == "updated-meta");
    CHECK(acct.disabled);
    binding = store.account_proxy(id);
    REQUIRE(binding.has_value());
    CHECK(binding->proxy_id == "direct");
    CHECK(binding->pinned);

    // Also accepts "global" and clears on "".
    store.update_account_metadata(id, {{"proxy_id", "global"}});
    REQUIRE(store.account_proxy(id).has_value());
    CHECK(store.account_proxy(id)->proxy_id == "global");
    CHECK(store.account_proxy(id)->pinned);

    store.update_account_metadata(id, {{"proxy_id", ""}});
    CHECK_FALSE(store.account_proxy(id).has_value());

    // Invalid proxy_id rejects with 400 and leaves name/disabled untouched.
    for (const auto &bad : json::array{"auto", "AUTO", "DIRECT", "bad/id", 42, nullptr}) {
        try {
            store.update_account_metadata(id, {{"name", "should-not-apply"}, {"proxy_id", bad}});
            FAIL("Expected invalid proxy_id in metadata patch to fail");
        } catch (const Error &err) {
            CHECK(err.status == 400);
            CHECK(err.code == "invalid_account");
        }
    }
    CHECK(store.account(id).name == "updated-meta");

    // Missing account fails with 404.
    try {
        store.update_account_metadata("missing", {{"proxy_id", "jp-1"}});
        FAIL("Expected missing account to fail with 404");
    } catch (const Error &err) {
        CHECK(err.status == 404);
        CHECK(err.code == "account_not_found");
    }
}

TEST_CASE("vault export/import round-trips pinned proxy_id while preserving legacy compatibility",
          "[store][vault][proxy-pool]") {
    AdminDirectory src_dir;
    AdminDirectory dst_dir;
    Config src_cfg;
    src_cfg.data_dir = src_dir.path;
    Config dst_cfg;
    dst_cfg.data_dir = dst_dir.path;

    Store src_store(src_dir.path);
    const auto pinned_id = add(src_store, "pinned-acct");
    const auto sticky_id = add(src_store, "sticky-acct");
    const auto none_id = add(src_store, "plain-acct");

    src_store.set_account_proxy(pinned_id, "jp-1", true);
    src_store.set_account_proxy(sticky_id, "us-2", false);

    vault::ExportOptions opts;
    opts.iterations = vault::kMinIterations;
    opts.include_models = false;
    const auto exported = vault::export_store(src_store, src_cfg, "vault-proxy-pass-2026", opts);
    CHECK(exported.accounts_exported == 3);

    // Inspect decrypted JSON: only pinned proxy_id is exported; sticky/unpinned is omitted.
    const std::string plaintext = vault::open_bytes(exported.bytes, "vault-proxy-pass-2026");
    const auto parsed = json::parse(plaintext).as_object();
    const auto &accounts_arr = parsed.at("accounts").as_array();
    REQUIRE(accounts_arr.size() == 3);
    bool saw_pinned = false, saw_sticky = false, saw_plain = false;
    for (const auto &item : accounts_arr) {
        const auto &obj = item.as_object();
        const auto aid = string_or(obj, "id");
        if (aid == pinned_id) {
            saw_pinned = true;
            REQUIRE(obj.contains("proxy_id"));
            CHECK(obj.at("proxy_id") == "jp-1");
        } else if (aid == sticky_id) {
            saw_sticky = true;
            CHECK_FALSE(obj.contains("proxy_id"));
        } else if (aid == none_id) {
            saw_plain = true;
            CHECK_FALSE(obj.contains("proxy_id"));
        }
    }
    CHECK(saw_pinned);
    CHECK(saw_sticky);
    CHECK(saw_plain);

    // Import into destination store: pinned_id restored with pinned=true, others remain unbound.
    Store dst_store(dst_dir.path);
    const auto imported = vault::import_store(dst_store, dst_cfg, exported.bytes, "vault-proxy-pass-2026");
    CHECK(imported.at("imported") == 3);
    const auto restored = dst_store.account_proxy(pinned_id);
    REQUIRE(restored.has_value());
    CHECK(restored->proxy_id == "jp-1");
    CHECK(restored->pinned);
    CHECK_FALSE(dst_store.account_proxy(sticky_id).has_value());
    CHECK_FALSE(dst_store.account_proxy(none_id).has_value());

    // Legacy vault payload without "proxy_id" or with null "proxy_id" decodes cleanly.
    json::object legacy_payload = parsed;
    for (auto &item : legacy_payload.at("accounts").as_array()) {
        auto &obj = item.as_object();
        if (string_or(obj, "id") == pinned_id) obj.erase("proxy_id");
        if (string_or(obj, "id") == none_id) obj["proxy_id"] = nullptr;
    }
    const std::string legacy_blob =
        vault::seal_bytes(json::serialize(legacy_payload), "vault-proxy-pass-2026", vault::kMinIterations);
    AdminDirectory legacy_dst_dir;
    Store legacy_dst_store(legacy_dst_dir.path);
    const auto legacy_imported =
        vault::import_store(legacy_dst_store, dst_cfg, legacy_blob, "vault-proxy-pass-2026");
    CHECK(legacy_imported.at("imported") == 3);
    CHECK_FALSE(legacy_dst_store.account_proxy(pinned_id).has_value());
    CHECK_FALSE(legacy_dst_store.account_proxy(none_id).has_value());

    // Invalid proxy_id in vault payload is rejected.
    json::object bad_payload = parsed;
    bad_payload.at("accounts").as_array().front().as_object()["proxy_id"] = "auto";
    const std::string bad_blob =
        vault::seal_bytes(json::serialize(bad_payload), "vault-proxy-pass-2026", vault::kMinIterations);
    CHECK_THROWS_AS(vault::import_store(legacy_dst_store, dst_cfg, bad_blob, "vault-proxy-pass-2026"), Error);

    // Direct Store::import_vault_accounts sets pinned proxy_id and rejects invalid proxy_id.
    VaultAccountRecord direct_rec;
    direct_rec.account = src_store.account(none_id);
    direct_rec.proxy_id = "direct";
    CHECK_NOTHROW(legacy_dst_store.import_vault_accounts({direct_rec}, dst_cfg));
    const auto direct_binding = legacy_dst_store.account_proxy(none_id);
    REQUIRE(direct_binding.has_value());
    CHECK(direct_binding->proxy_id == "direct");
    CHECK(direct_binding->pinned);

    direct_rec.proxy_id = "bad/proxy";
    CHECK_THROWS_AS(legacy_dst_store.import_vault_accounts({direct_rec}, dst_cfg), Error);
}
