// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#pragma once
#include "config.hpp"
#include "store.hpp"
#include <array>
#include <cstdint>
#include <optional>
#include <string>
#include <string_view>
#include <vector>

namespace ais2api::vault {

// .ais2vault v1 binary layout:
//   Bytes  0.. 7 (8B) : Magic "AIS2VLT\x01"
//   Bytes  8..11 (4B) : KDF iterations (uint32 little-endian, 100000..5000000)
//   Bytes 12..27 (16B): Random salt
//   Bytes 28..39 (12B): Random AES-256-GCM nonce
//   Bytes 40..55 (16B): AES-256-GCM authentication tag
//   Bytes 56..end     : Ciphertext (AES-256-GCM; AAD = Bytes 0..39)
inline constexpr std::array<std::uint8_t, 8> kMagic = {'A', 'I', 'S', '2', 'V', 'L', 'T', 0x01};
inline constexpr std::size_t kHeaderAadBytes = 40;
inline constexpr std::size_t kSaltBytes = 16;
inline constexpr std::size_t kNonceBytes = 12;
inline constexpr std::size_t kTagBytes = 16;
inline constexpr std::size_t kMinVaultBytes = kHeaderAadBytes + kTagBytes;
inline constexpr std::uint32_t kDefaultIterations = 600000;
inline constexpr std::uint32_t kMinIterations = 100000;
inline constexpr std::uint32_t kMaxIterations = 5000000;
inline constexpr std::size_t kMinPassphraseBytes = 8;

struct ExportOptions {
    std::vector<std::string> account_ids;
    bool include_models = true;
    std::uint32_t iterations = kDefaultIterations;
};

struct ExportResult {
    std::string bytes;
    std::size_t accounts_exported = 0;
    std::string sha256_hex;
};

std::string base64_encode(std::string_view input);
std::string base64_decode(std::string_view input);

// Encrypts plaintext UTF-8 JSON bytes into .ais2vault v1 format.
// Explicit salt/nonce are intended for deterministic cross-language test vectors.
std::string seal_bytes(std::string_view plaintext, std::string_view passphrase,
                       std::uint32_t iterations = kDefaultIterations,
                       std::optional<std::array<std::uint8_t, kSaltBytes>> explicit_salt = std::nullopt,
                       std::optional<std::array<std::uint8_t, kNonceBytes>> explicit_nonce = std::nullopt);

// Decrypts and authenticates .ais2vault v1 bytes, returning the plaintext JSON.
std::string open_bytes(std::string_view vault_bytes, std::string_view passphrase);

// Exports selected (or all) accounts, fingerprints, Firefox identities,
// optional pinned proxy IDs (no URLs or passwords) and optional model catalog
// from `store` into an encrypted .ais2vault v1 blob.
ExportResult export_store(Store &store, const Config &config, std::string_view passphrase,
                          const ExportOptions &options = {});

// Decrypts a .ais2vault v1 blob and idempotently merges accounts, seeds,
// fingerprints, Firefox identities, benefit tiers, optional pinned proxy IDs
// and optional model catalog.
json::object import_store(Store &store, const Config &config, std::string_view vault_bytes,
                          std::string_view passphrase);

} // namespace ais2api::vault
