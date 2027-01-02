// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#pragma once
#include "config.hpp"
#include <map>
#include <memory>
#include <optional>
namespace ais2api {
namespace fpgen {
class Model;
}
fs::path executable_path();
int run_process(const std::vector<std::string> &args);
void spawn_service(const Config &config);
// Environment variable overrides needed to pass `effective`'s differences from
// the on-disk config file into a detached child service.
std::map<std::string, std::string> child_overrides(const Config &effective);
class InstanceLock {
  public:
    explicit InstanceLock(const fs::path &directory);
    ~InstanceLock();

  private:
    struct Impl;
    std::unique_ptr<Impl> impl_;
};
json::object local_call(const Config &config, const json::object &command);
class ControlServer {
  public:
    using Handler = std::function<json::object(const json::object &)>;
    ControlServer(const Config &config, Handler handler);
    ~ControlServer();

  private:
    struct Impl;
    std::unique_ptr<Impl> impl_;
};
int serve(Config config);
class GenerationBackend;
int serve_with_backend(Config config, std::unique_ptr<GenerationBackend> backend);
// Test-only hook: when > 0, overrides the timed debug_logging steady_timer wait
// duration in milliseconds (preserving duration_seconds validation and reporting);
// 0 restores normal real-time expiration.
void set_debug_logging_test_timeout_ms(std::int64_t timeout_ms);
// Prepares `backend` ("camoufox" or "spidermonkey"), or by
// default every backend the default and the stored accounts need.
json::object setup_runtime(Config &config, bool approve_system_changes = false, std::string_view backend = {});
// Installs the pinned fpgen model under `config.data_dir` unless embedded.
json::object setup_fpgen_model(const Config &config);
// Whether `backend` ("camoufox" or "spidermonkey") is compiled in and its
// local runtime assets are installed and ready to launch.
bool firefox_backend_ready(std::string_view backend, const Config &config,
                           const fs::path &program_directory = Config::default_directory());
// The Ubuntu 24.04 or Debian 13 packages Camoufox runs with; another
// os-release is rejected.
std::vector<std::string> camoufox_linux_packages(std::string_view os_release);
// Those of `packages` a dpkg status file (var/lib/dpkg/status) does not record
// as installed, in their order.
std::vector<std::string> missing_packages(std::string_view dpkg_status, const std::vector<std::string> &packages);
// On Termux Camoufox runs in this proot-distro container, Ubuntu 24.04, which setup creates.
inline constexpr std::string_view termux_container = "ais2api-browser";
// The container's rootfs; empty when there is none.
fs::path termux_container_rootfs();
// Checks every backend the default and the stored accounts need; `stored`
// defaults to the stored_backends() of the data directory.
json::object doctor(const Config &config, const fs::path &program_directory = Config::default_directory(),
                    std::optional<std::vector<std::string>> stored = std::nullopt);
json::object doctor(const Config &config, const fs::path &program_directory,
                    std::optional<std::vector<std::string>> stored, std::string_view platform);
// Removes the per-launch browser profiles (runtime/browser-<hex> and
// runtime/camoufox-<hex>) a forcibly ended service left behind; installs and
// other runtime directories are never touched. Call it only while holding
// the instance lock. Returns how many were removed.
std::size_t remove_profile_leftovers(const fs::path &data_dir);
// This host's runtime platform key: "windows-x64", "linux-x64", "linux-arm64" or
// "termux-arm64"; empty on a platform setup does not support.
std::string runtime_platform();
// Rolls `backend` back, by default the default backend.
json::object rollback_runtime(Config &config, const fs::path &program_directory = Config::default_directory(),
                              std::string_view backend = {});
void download_verified(std::string_view url, const fs::path &destination, std::string_view digest,
                       std::string_view proxy = {}, std::uint64_t expected_size = 0);
// `keep`, when given, names the entries (by their '/'-separated path) that
// are written; the others are checked as strictly but skipped.
void extract_archive(const fs::path &archive, const fs::path &destination,
                     const std::function<bool(std::string_view)> &keep = {});
// The fpgen model the Camoufox backend generates identities from, pinned by
// runtime-manifest.json and installed by setup.
struct FpgenModelPin {
    std::string tag, url, sha256;
    std::uint64_t size = 0;
    std::map<std::string, std::string> file_sha256;  // the archive's files
};
FpgenModelPin fpgen_model_pin();  // from the runtime manifest
FpgenModelPin fpgen_model_pin(const json::object &manifest);
// <data_dir>/runtime/fpgen/<tag with '/' as '-'>
fs::path fpgen_model_directory(const fs::path &data_dir, const FpgenModelPin &pin);
// "installed"; "missing"; "damaged": setup's, but not the pinned files;
// "foreign": not created by setup, so setup leaves it alone.
std::string fpgen_model_state(const fs::path &directory, const FpgenModelPin &pin);
// Installs the model from its downloaded archive, replacing a damaged one.
void install_fpgen_model(const fs::path &archive, const fs::path &directory, const FpgenModelPin &pin);
// Whether a dev bundle embeds this pin's model. setup then installs none.
bool fpgen_model_embedded(const FpgenModelPin &pin);
// The pin's model: the embedded one, else setup's install under `data_dir`.
fpgen::Model load_fpgen_model(const fs::path &data_dir, const FpgenModelPin &pin);
// The Camoufox build the Camoufox backend runs, pinned per platform by
// runtime-manifest.json and installed by setup.
struct CamoufoxPin {
    std::string version, platform, url, sha256;
    std::uint64_t size = 0;
};
// Empty when the manifest pins no Camoufox for the platform.
std::optional<CamoufoxPin> camoufox_pin(const json::object &manifest, std::string_view platform);
std::optional<CamoufoxPin> camoufox_pin();  // this host's, from the runtime manifest
// The browser executable in a Camoufox install for `platform`: camoufox.exe
// on Windows, camoufox-bin elsewhere.
std::string_view camoufox_program(std::string_view platform);
// Whether setup extracts an archive entry for `platform`. An identity always
// presents the host's own OS. On Windows the bundled fonts are left out but
// for the emoji font Firefox bundles, and Camoufox renders with the system's
// fonts; on Linux the font groups a Linux identity reads are kept, with the
// Linux fontconfig, and the other OSes' left out. So is uBlock Origin, which
// ais2api never loads.
bool camoufox_keeps(std::string_view platform, std::string_view relative);
fs::path camoufox_root(const fs::path &data_dir);  // <data_dir>/runtime/camoufox
// <data_dir>/runtime/camoufox/<version>-<platform>
fs::path camoufox_directory(const fs::path &data_dir, const CamoufoxPin &pin);
// As fpgen_model_state: "installed", "missing", "damaged" or "foreign".
std::string camoufox_state(const fs::path &directory, const CamoufoxPin &pin);
// Installs Camoufox from its downloaded archive, replacing a damaged install.
void install_camoufox(const fs::path &archive, const fs::path &directory, const CamoufoxPin &pin);
// runtime/camoufox/current.json: the install the backend runs, the one
// before it, and whether a rollback holds the current one until setup runs
// again. Both are directory names under camoufox_root.
struct CamoufoxSelection {
    std::string current, previous;
    bool held = false;
};
CamoufoxSelection camoufox_selection(const fs::path &data_dir);
// Makes `name` current; a different former current becomes previous. Other
// installs setup made are removed.
void select_camoufox(const fs::path &data_dir, const std::string &name);
// Swaps current and previous, and holds the result.
void hold_previous_camoufox(const fs::path &data_dir);
// <program_directory>/camoufox-runtime/<version>-<platform>: the Camoufox a
// dev bundle carries, laid out as setup installs it.
fs::path camoufox_bundle_directory(const fs::path &program_directory, const CamoufoxPin &pin);
// The executable the Camoufox backend runs: browser_executable when it names
// Camoufox ("browser_executable"), else the pinned build bundled beside the
// program ("bundle"), else setup's current install ("setup"). The path is
// empty when there is none.
struct CamoufoxExecutable {
    fs::path path;
    std::string source;
};
CamoufoxExecutable camoufox_executable(const Config &config,
                                       const fs::path &program_directory = Config::default_directory());
std::string fetch_public_media(std::string_view url, std::size_t limit, std::string_view proxy = {},
                               std::stop_token cancel = {});
} // namespace ais2api
