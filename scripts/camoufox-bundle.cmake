# Copyright (c) 2026 Mana Nekoha (mananekoha114)
# SPDX-License-Identifier: MPL-2.0
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.

# A bundled distribution (release client or dev bundle) may carry the pinned
# Camoufox install setup produced, copied to bin/camoufox-runtime/ as is.
set(AIS2API_CAMOUFOX_BUNDLE_DIR "" CACHE PATH "A Camoufox install setup made, carried beside the binary")
if(AIS2API_CAMOUFOX_BUNDLE_DIR)
  if(WIN32 AND CMAKE_SIZEOF_VOID_P EQUAL 8)
    set(camoufox_platform windows-x64)
    set(camoufox_program camoufox.exe)
  elseif(CMAKE_SYSTEM_NAME STREQUAL "Linux" AND CMAKE_SYSTEM_PROCESSOR MATCHES "^(x86_64|AMD64|amd64)$")
    set(camoufox_platform linux-x64)
    set(camoufox_program camoufox-bin)
  elseif(CMAKE_SYSTEM_NAME STREQUAL "Linux" AND CMAKE_SIZEOF_VOID_P EQUAL 8 AND CMAKE_SYSTEM_PROCESSOR MATCHES "^(aarch64|arm64|ARM64)$")
    set(camoufox_platform linux-arm64)
    set(camoufox_program camoufox-bin)
  else()
    message(FATAL_ERROR "Bundled Camoufox supports Windows x64, Linux x64, and Linux ARM64 only")
  endif()
  file(READ "${CMAKE_CURRENT_SOURCE_DIR}/runtime-manifest.json" camoufox_manifest)
  string(JSON camoufox_version GET "${camoufox_manifest}" camoufox version)
  string(JSON camoufox_sha256 GET "${camoufox_manifest}" camoufox artifacts ${camoufox_platform} sha256)
  string(REGEX REPLACE "-.*$" "" camoufox_firefox_version "${camoufox_version}")
  get_filename_component(camoufox_bundle "${AIS2API_CAMOUFOX_BUNDLE_DIR}" ABSOLUTE)
  # Checked when it is installed, since setup may run after configuration.
  install(CODE "set(BUNDLE [[${camoufox_bundle}]])
set(VERSION [[${camoufox_version}]])
set(PLATFORM ${camoufox_platform})
set(PROGRAM ${camoufox_program})
set(SHA256 [[${camoufox_sha256}]])
include([[${CMAKE_CURRENT_SOURCE_DIR}/scripts/check-camoufox-bundle.cmake]])")
  install(DIRECTORY "${camoufox_bundle}/"
    DESTINATION "bin/camoufox-runtime/${camoufox_version}-${camoufox_platform}" USE_SOURCE_PERMISSIONS)
  set(camoufox_source_notice "${CMAKE_CURRENT_BINARY_DIR}/generated/camoufox-SOURCE_AND_LICENSE.txt")
  file(WRITE "${camoufox_source_notice}"
"Camoufox Bundled Runtime — Source Code & License Notice

Component: Camoufox
Bundled Version: ${camoufox_version}
Target Platform: ${camoufox_platform}
Archive SHA-256: ${camoufox_sha256}
License: Mozilla Public License, Version 2.0 (MPL-2.0)
License Text: https://mozilla.org/MPL/2.0/ (also installed at share/doc/ais2api/LICENSE)

Corresponding Source Code:
- Official Camoufox repository (pinned tag v${camoufox_version}):
  https://github.com/daijro/camoufox (tag v${camoufox_version})
  https://github.com/daijro/camoufox/releases/tag/v${camoufox_version}
- Upstream Mozilla Firefox ${camoufox_firefox_version} source archive:
  https://archive.mozilla.org/pub/firefox/releases/${camoufox_firefox_version}/source/

This package distributes the unmodified official Camoufox binary release
matching runtime-manifest.json. For full source code offers covering ais2api,
SpiderMonkey, and Camoufox, see share/doc/ais2api/SOURCE_OFFER.md.
")
  install(FILES "${camoufox_source_notice}"
    RENAME SOURCE_AND_LICENSE.txt
    DESTINATION share/doc/ais2api/licenses/camoufox)
endif()
