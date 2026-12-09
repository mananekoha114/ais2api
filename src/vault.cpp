// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#include "ais2api/vault.hpp"
#include "ais2api/backend_router.hpp"
#include "ais2api/region.hpp"
#include "ais2api/tier_quota.hpp"
#include <openssl/crypto.h>
#include <openssl/evp.h>
#include <openssl/rand.h>
#include <algorithm>
#include <cstring>
#include <limits>
#include <memory>

namespace ais2api::vault {
namespace {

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

void validate_passphrase(std::string_view passphrase) {
    if (passphrase.size() < kMinPassphraseBytes || passphrase.size() > 4096)
        throw Error(400, "invalid_passphrase", "Vault passphrase must be 8..4096 bytes");
}

void validate_iterations(std::uint32_t iterations) {
    if (iterations < kMinIterations || iterations > kMaxIterations)
        throw Error(400, "invalid_vault_iterations", "Vault KDF iterations must be 100000..5000000");
}

struct KeyGuard {
    std::array<std::uint8_t, 32> bytes{};
    ~KeyGuard() { OPENSSL_cleanse(bytes.data(), bytes.size()); }
};

struct SecretStringGuard {
    std::string *secret;
    explicit SecretStringGuard(std::string &s) : secret(&s) {}
    SecretStringGuard(const SecretStringGuard &) = delete;
    SecretStringGuard &operator=(const SecretStringGuard &) = delete;
    void release() noexcept { secret = nullptr; }
    ~SecretStringGuard() {
        if (secret && !secret->empty())
            OPENSSL_cleanse(secret->data(), secret->size());
    }
};

void derive_key(std::string_view passphrase, const std::uint8_t *salt, std::uint32_t iterations,
                KeyGuard &out) {
    if (PKCS5_PBKDF2_HMAC(passphrase.data(), static_cast<int>(passphrase.size()), salt,
                          static_cast<int>(kSaltBytes), static_cast<int>(iterations),
                          EVP_sha256(), static_cast<int>(out.bytes.size()), out.bytes.data()) != 1)
        throw Error(500, "vault_kdf_failed", "Failed to derive vault encryption key");
}

std::optional<std::int64_t> safe_integer(const json::value &value) {
    if (value.is_int64()) return value.as_int64();
    if (value.is_uint64()) {
        return static_cast<std::int64_t>(std::min<std::uint64_t>(
            value.as_uint64(),
            static_cast<std::uint64_t>(std::numeric_limits<std::int64_t>::max())));
    }
    return std::nullopt;
}

} // namespace

std::string base64_encode(std::string_view input) {
    static constexpr char kAlphabet[] =
        "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    std::string out;
    out.reserve(((input.size() + 2) / 3) * 4);
    std::size_t i = 0;
    const auto *data = reinterpret_cast<const std::uint8_t *>(input.data());
    while (i + 3 <= input.size()) {
        const std::uint32_t n = (static_cast<std::uint32_t>(data[i]) << 16) |
                                (static_cast<std::uint32_t>(data[i + 1]) << 8) |
                                static_cast<std::uint32_t>(data[i + 2]);
        out.push_back(kAlphabet[(n >> 18) & 0x3Fu]);
        out.push_back(kAlphabet[(n >> 12) & 0x3Fu]);
        out.push_back(kAlphabet[(n >> 6) & 0x3Fu]);
        out.push_back(kAlphabet[n & 0x3Fu]);
        i += 3;
    }
    const std::size_t rem = input.size() - i;
    if (rem == 1) {
        const std::uint32_t n = static_cast<std::uint32_t>(data[i]) << 16;
        out.push_back(kAlphabet[(n >> 18) & 0x3Fu]);
        out.push_back(kAlphabet[(n >> 12) & 0x3Fu]);
        out.push_back('=');
        out.push_back('=');
    } else if (rem == 2) {
        const std::uint32_t n = (static_cast<std::uint32_t>(data[i]) << 16) |
                                (static_cast<std::uint32_t>(data[i + 1]) << 8);
        out.push_back(kAlphabet[(n >> 18) & 0x3Fu]);
        out.push_back(kAlphabet[(n >> 12) & 0x3Fu]);
        out.push_back(kAlphabet[(n >> 6) & 0x3Fu]);
        out.push_back('=');
    }
    return out;
}

std::string base64_decode(std::string_view input) {
    auto decode_char = [](unsigned char c) -> int {
        if (c >= 'A' && c <= 'Z') return c - 'A';
        if (c >= 'a' && c <= 'z') return c - 'a' + 26;
        if (c >= '0' && c <= '9') return c - '0' + 52;
        if (c == '+') return 62;
        if (c == '/') return 63;
        return -1;
    };
    std::string cleaned;
    cleaned.reserve(input.size());
    for (unsigned char c : input) {
        if (c == ' ' || c == '\t' || c == '\r' || c == '\n') continue;
        cleaned.push_back(static_cast<char>(c));
    }
    if (cleaned.size() % 4 != 0)
        throw Error(400, "invalid_base64", "Base64 payload length must be a multiple of 4");
    std::string out;
    out.reserve((cleaned.size() / 4) * 3);
    for (std::size_t i = 0; i < cleaned.size(); i += 4) {
        const int a = decode_char(static_cast<unsigned char>(cleaned[i]));
        const int b = decode_char(static_cast<unsigned char>(cleaned[i + 1]));
        const bool pad2 = cleaned[i + 2] == '=';
        const bool pad3 = cleaned[i + 3] == '=';
        if (a < 0 || b < 0 || (pad2 && !pad3))
            throw Error(400, "invalid_base64", "Invalid Base64 character or padding");
        if ((pad2 || pad3) && i + 4 != cleaned.size())
            throw Error(400, "invalid_base64", "Base64 padding is only allowed at the end");
        const int c = pad2 ? 0 : decode_char(static_cast<unsigned char>(cleaned[i + 2]));
        const int d = pad3 ? 0 : decode_char(static_cast<unsigned char>(cleaned[i + 3]));
        if (c < 0 || d < 0)
            throw Error(400, "invalid_base64", "Invalid Base64 character");
        const std::uint32_t n = (static_cast<std::uint32_t>(a) << 18) |
                                (static_cast<std::uint32_t>(b) << 12) |
                                (static_cast<std::uint32_t>(c) << 6) |
                                static_cast<std::uint32_t>(d);
        out.push_back(static_cast<char>((n >> 16) & 0xFFu));
        if (!pad2) out.push_back(static_cast<char>((n >> 8) & 0xFFu));
        if (!pad3) out.push_back(static_cast<char>(n & 0xFFu));
    }
    return out;
}

std::string seal_bytes(std::string_view plaintext, std::string_view passphrase,
                       std::uint32_t iterations,
                       std::optional<std::array<std::uint8_t, kSaltBytes>> explicit_salt,
                       std::optional<std::array<std::uint8_t, kNonceBytes>> explicit_nonce) {
    validate_passphrase(passphrase);
    validate_iterations(iterations);
    if (plaintext.size() > 64u * 1024u * 1024u)
        throw Error(413, "vault_too_large", "Vault plaintext exceeds maximum size");

    std::array<std::uint8_t, kSaltBytes> salt{};
    if (explicit_salt) {
        salt = *explicit_salt;
    } else if (RAND_bytes(salt.data(), static_cast<int>(salt.size())) != 1) {
        throw Error(500, "vault_rng_failed", "Cannot generate vault salt");
    }

    std::array<std::uint8_t, kNonceBytes> nonce{};
    if (explicit_nonce) {
        nonce = *explicit_nonce;
    } else if (RAND_bytes(nonce.data(), static_cast<int>(nonce.size())) != 1) {
        throw Error(500, "vault_rng_failed", "Cannot generate vault nonce");
    }

    KeyGuard key;
    derive_key(passphrase, salt.data(), iterations, key);

    std::string out(kMinVaultBytes + plaintext.size(), '\0');
    auto *buf = reinterpret_cast<std::uint8_t *>(out.data());
    std::memcpy(buf, kMagic.data(), kMagic.size());
    write_u32_le(buf + 8, iterations);
    std::memcpy(buf + 12, salt.data(), kSaltBytes);
    std::memcpy(buf + 28, nonce.data(), kNonceBytes);

    std::unique_ptr<EVP_CIPHER_CTX, decltype(&EVP_CIPHER_CTX_free)> ctx(EVP_CIPHER_CTX_new(),
                                                                        EVP_CIPHER_CTX_free);
    if (!ctx) throw Error(500, "vault_crypto_failed", "Cannot allocate cipher context");

    if (EVP_EncryptInit_ex(ctx.get(), EVP_aes_256_gcm(), nullptr, nullptr, nullptr) != 1 ||
        EVP_CIPHER_CTX_ctrl(ctx.get(), EVP_CTRL_GCM_SET_IVLEN, static_cast<int>(kNonceBytes),
                            nullptr) != 1 ||
        EVP_EncryptInit_ex(ctx.get(), nullptr, nullptr, key.bytes.data(), nonce.data()) != 1)
        throw Error(500, "vault_crypto_failed", "Cannot initialize AES-256-GCM encryption");

    int len = 0;
    if (EVP_EncryptUpdate(ctx.get(), nullptr, &len, buf, static_cast<int>(kHeaderAadBytes)) != 1)
        throw Error(500, "vault_crypto_failed", "Cannot authenticate vault header");

    int cipher_len = 0;
    if (!plaintext.empty()) {
        if (EVP_EncryptUpdate(ctx.get(), buf + kMinVaultBytes, &cipher_len,
                              reinterpret_cast<const std::uint8_t *>(plaintext.data()),
                              static_cast<int>(plaintext.size())) != 1)
            throw Error(500, "vault_crypto_failed", "AES-256-GCM encryption failed");
    }

    int final_len = 0;
    if (EVP_EncryptFinal_ex(ctx.get(), buf + kMinVaultBytes + cipher_len, &final_len) != 1)
        throw Error(500, "vault_crypto_failed", "AES-256-GCM finalization failed");

    if (EVP_CIPHER_CTX_ctrl(ctx.get(), EVP_CTRL_GCM_GET_TAG, static_cast<int>(kTagBytes),
                            buf + kHeaderAadBytes) != 1)
        throw Error(500, "vault_crypto_failed", "Cannot extract AES-256-GCM tag");

    out.resize(kMinVaultBytes + static_cast<std::size_t>(cipher_len + final_len));
    return out;
}

std::string open_bytes(std::string_view vault_bytes, std::string_view passphrase) {
    validate_passphrase(passphrase);
    if (vault_bytes.size() < kMinVaultBytes)
        throw Error(400, "invalid_vault", "Vault payload is truncated");
    if (vault_bytes.size() > 64u * 1024u * 1024u)
        throw Error(413, "vault_too_large", "Vault payload exceeds maximum size");

    const auto *buf = reinterpret_cast<const std::uint8_t *>(vault_bytes.data());
    if (std::memcmp(buf, kMagic.data(), kMagic.size()) != 0)
        throw Error(400, "invalid_vault", "Unrecognized vault magic or version");

    const std::uint32_t iterations = read_u32_le(buf + 8);
    validate_iterations(iterations);
    const std::uint8_t *salt = buf + 12;
    const std::uint8_t *nonce = buf + 28;
    const std::uint8_t *tag = buf + 40;
    const std::uint8_t *ciphertext = buf + kMinVaultBytes;
    const std::size_t ciphertext_len = vault_bytes.size() - kMinVaultBytes;

    KeyGuard key;
    derive_key(passphrase, salt, iterations, key);

    std::unique_ptr<EVP_CIPHER_CTX, decltype(&EVP_CIPHER_CTX_free)> ctx(EVP_CIPHER_CTX_new(),
                                                                        EVP_CIPHER_CTX_free);
    if (!ctx) throw Error(500, "vault_crypto_failed", "Cannot allocate cipher context");

    if (EVP_DecryptInit_ex(ctx.get(), EVP_aes_256_gcm(), nullptr, nullptr, nullptr) != 1 ||
        EVP_CIPHER_CTX_ctrl(ctx.get(), EVP_CTRL_GCM_SET_IVLEN, static_cast<int>(kNonceBytes),
                            nullptr) != 1 ||
        EVP_DecryptInit_ex(ctx.get(), nullptr, nullptr, key.bytes.data(), nonce) != 1)
        throw Error(500, "vault_crypto_failed", "Cannot initialize AES-256-GCM decryption");

    int len = 0;
    if (EVP_DecryptUpdate(ctx.get(), nullptr, &len, buf, static_cast<int>(kHeaderAadBytes)) != 1)
        throw Error(500, "vault_crypto_failed", "Cannot authenticate vault header");

    std::string plaintext(ciphertext_len, '\0');
    SecretStringGuard plaintext_guard(plaintext);
    int plain_len = 0;
    if (ciphertext_len > 0) {
        if (EVP_DecryptUpdate(ctx.get(), reinterpret_cast<std::uint8_t *>(plaintext.data()),
                              &plain_len, ciphertext, static_cast<int>(ciphertext_len)) != 1)
            throw Error(400, "vault_decrypt_failed", "Vault decryption failed");
    }

    std::array<std::uint8_t, kTagBytes> tag_copy{};
    std::memcpy(tag_copy.data(), tag, kTagBytes);
    if (EVP_CIPHER_CTX_ctrl(ctx.get(), EVP_CTRL_GCM_SET_TAG, static_cast<int>(kTagBytes),
                            tag_copy.data()) != 1)
        throw Error(500, "vault_crypto_failed", "Cannot apply AES-256-GCM tag");

    int final_len = 0;
    if (EVP_DecryptFinal_ex(ctx.get(),
                            reinterpret_cast<std::uint8_t *>(plaintext.data()) + plain_len,
                            &final_len) != 1)
        throw Error(400, "vault_decrypt_failed", "Invalid vault passphrase or corrupted vault data");

    plaintext.resize(static_cast<std::size_t>(plain_len + final_len));
    plaintext_guard.release();
    return plaintext;
}

ExportResult export_store(Store &store, const Config &config, std::string_view passphrase,
                          const ExportOptions &options) {
    validate_passphrase(passphrase);
    validate_iterations(options.iterations);

    std::vector<Account> selected;
    if (!options.account_ids.empty()) {
        selected.reserve(options.account_ids.size());
        for (const auto &id : options.account_ids) {
            if (id.empty()) continue;
            selected.push_back(store.account(id));
        }
    } else {
        selected = store.accounts();
    }

    json::array exported_accounts;
    for (const auto &account : selected) {
        const auto fp = store.fingerprint(account.id);
        const auto firefox = store.firefox_identity(account.id);
        const auto tier = store.benefit_tier(account.id);
        const std::string backend =
            fp.backend.empty() ? std::string(adopted_backend(config.browser_backend)) : fp.backend;

        exported_accounts.push_back(json::object{
            {"id", account.id},
            {"name", account.name},
            {"email", account.email},
            {"auth_user", account.auth_user},
            {"disabled", account.disabled},
            {"benefit_tier", tier},
            {"storage_state", account.storage_state},
            {"fingerprint",
             json::object{{"seed", fp.seed},
                          {"timezone", fp.timezone},
                          {"locale", fp.locale},
                          {"backend", backend}}},
            {"firefox_identity",
             firefox ? json::value(*firefox) : json::value(nullptr)}});
    }

    json::value catalog_value(nullptr);
    if (options.include_models) {
        auto catalog = store.model_catalog();
        if (!catalog.models.empty()) {
            catalog_value = json::object{
                {"account_id", catalog.account_id},
                {"models", std::move(catalog.models)},
                {"saved_at", catalog.saved_at}};
        }
    }

    json::object payload{
        {"version", 1},
        {"exported_at", unix_seconds()},
        {"accounts", std::move(exported_accounts)},
        {"model_catalog", std::move(catalog_value)}};

    std::string plaintext = json::serialize(payload);
    SecretStringGuard plaintext_guard(plaintext);
    std::string encrypted = seal_bytes(plaintext, passphrase, options.iterations);
    std::string digest = sha256(encrypted);
    return ExportResult{std::move(encrypted), selected.size(), std::move(digest)};
}

json::object import_store(Store &store, const Config &config, std::string_view vault_bytes,
                          std::string_view passphrase) {
    std::string plaintext = open_bytes(vault_bytes, passphrase);
    SecretStringGuard plaintext_guard(plaintext);
    boost::system::error_code ec;
    auto parsed = json::parse(plaintext, ec);
    if (ec || !parsed.is_object())
        throw Error(400, "invalid_vault_payload", "Vault payload must be a JSON object");

    const auto &root = parsed.as_object();
    const auto *ver = root.if_contains("version");
    const auto ver_num = ver ? safe_integer(*ver) : std::nullopt;
    if (!ver_num || *ver_num != 1)
        throw Error(400, "invalid_vault_payload", "Unsupported vault payload version");

    const auto *accounts_val = root.if_contains("accounts");
    if (!accounts_val || !accounts_val->is_array())
        throw Error(400, "invalid_vault_payload", "Vault payload must contain an accounts array");

    std::vector<VaultAccountRecord> records;
    records.reserve(accounts_val->as_array().size());
    for (const auto &item : accounts_val->as_array()) {
        if (!item.is_object())
            throw Error(400, "invalid_vault_payload", "Vault account entry must be an object");
        const auto &obj = item.as_object();
        VaultAccountRecord rec;
        rec.account.id = string_or(obj, "id");
        if (rec.account.id.empty())
            throw Error(400, "invalid_vault_payload", "Vault account entry missing id");
        rec.account.name = string_or(obj, "name");
        rec.account.email = string_or(obj, "email");
        rec.account.auth_user = string_or(obj, "auth_user", "0");
        rec.account.disabled = bool_or(obj, "disabled", false);

        const auto *storage = obj.if_contains("storage_state");
        if (!storage || !storage->is_object())
            throw Error(400, "invalid_vault_payload", "Vault account entry missing storage_state");
        rec.account.storage_state = Store::normalize_storage_state(*storage);

        if (const auto *fp_val = obj.if_contains("fingerprint"); fp_val && !fp_val->is_null()) {
            if (!fp_val->is_object())
                throw Error(400, "invalid_vault_payload", "Vault fingerprint must be an object");
            const auto &fp = fp_val->as_object();
            if (const auto *seed_val = fp.if_contains("seed"); seed_val && !seed_val->is_null()) {
                const auto seed_num = safe_integer(*seed_val);
                if (!seed_num || *seed_num < 10000 || *seed_num > 99999)
                    throw Error(400, "invalid_vault_payload",
                                "Vault fingerprint seed must be in 10000..99999");
                rec.seed = static_cast<unsigned>(*seed_num);
            }
            if (const auto *v = fp.if_contains("timezone"); v && !v->is_null()) {
                if (!v->is_string())
                    throw Error(400, "invalid_vault_payload", "Vault timezone must be a string");
                std::string tz(v->as_string());
                if (!tz.empty() && !valid_timezone(tz))
                    throw Error(400, "invalid_timezone",
                                "Timezone must be an IANA name such as Asia/Shanghai");
                rec.timezone = std::move(tz);
            }
            if (const auto *v = fp.if_contains("locale"); v && !v->is_null()) {
                if (!v->is_string())
                    throw Error(400, "invalid_vault_payload", "Vault locale must be a string");
                std::string loc(v->as_string());
                if (!loc.empty() && !valid_locale(loc))
                    throw Error(400, "invalid_locale",
                                "Locale must be a language tag such as zh-CN");
                rec.locale = std::move(loc);
            }
            if (const auto *v = fp.if_contains("backend"); v && !v->is_null()) {
                if (!v->is_string())
                    throw Error(400, "invalid_vault_payload", "Vault backend must be a string");
                std::string backend_str(v->as_string());
                if (!backend_str.empty()) {
                    if (!valid_account_backend(backend_str))
                        throw Error(400, "invalid_vault_payload", "Invalid vault account backend");
                    if (backend_str == "spidermonkey" && !spidermonkey_available())
                        backend_str = "auto";
                    rec.backend = std::move(backend_str);
                }
            }
        }

        if (const auto *tier_val = obj.if_contains("benefit_tier");
            tier_val && !tier_val->is_null()) {
            if (!tier_val->is_string())
                throw Error(400, "invalid_vault_payload", "Vault benefit_tier must be a string");
            std::string tier(tier_val->as_string());
            if (!tier.empty()) {
                if (!known_tier(tier))
                    throw Error(400, "invalid_vault_payload", "Invalid vault benefit_tier");
                rec.benefit_tier = std::move(tier);
            }
        }

        if (const auto *ff = obj.if_contains("firefox_identity"); ff && !ff->is_null()) {
            if (!ff->is_object())
                throw Error(400, "invalid_vault_payload",
                            "Vault firefox_identity must be an object");
            const auto &identity = ff->as_object();
            const auto *id_seed = identity.if_contains("seed");
            const auto seed_num = id_seed ? safe_integer(*id_seed) : std::nullopt;
            if (!seed_num || *seed_num < 10000 || *seed_num > 99999)
                throw Error(400, "invalid_vault_payload",
                            "Vault firefox_identity seed must be in 10000..99999");
            rec.firefox_identity = identity;
        }

        records.push_back(std::move(rec));
    }

    std::string cat_account;
    json::array normalized_models;
    if (const auto *cat_val = root.if_contains("model_catalog"); cat_val && !cat_val->is_null()) {
        if (!cat_val->is_object())
            throw Error(400, "invalid_vault_payload", "Vault model_catalog must be an object");
        const auto &cat = cat_val->as_object();
        if (const auto *models_val = cat.if_contains("models"); models_val && !models_val->is_null()) {
            if (!models_val->is_array())
                throw Error(400, "invalid_vault_payload",
                            "Vault model_catalog.models must be an array");
            if (!models_val->as_array().empty()) {
                cat_account = string_or(cat, "account_id");
                normalized_models = models_val->as_array();
                for (auto &entry : normalized_models) {
                    if (entry.is_object()) {
                        auto &m = entry.as_object();
                        if (auto *s = m.if_contains("source");
                            s && s->is_string() && s->as_string() == "saved")
                            m.erase("source");
                    }
                }
            }
        }
    }

    json::array imported_summaries = store.import_vault_accounts(records, config);

    if (!normalized_models.empty()) {
        if (cat_account.empty() && !imported_summaries.empty())
            cat_account = string_or(imported_summaries.front().as_object(), "id");
        if (!cat_account.empty()) {
            store.save_models(cat_account, std::move(normalized_models));
        }
    }

    return json::object{{"imported", imported_summaries.size()},
                        {"accounts", std::move(imported_summaries)}};
}

} // namespace ais2api::vault
