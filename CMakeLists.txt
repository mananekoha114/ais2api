# Copyright (c) 2026 Mana Nekoha (mananekoha114)
# SPDX-License-Identifier: MPL-2.0
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.

cmake_minimum_required(VERSION 3.25)
if(POLICY CMP0154)
  cmake_policy(SET CMP0154 NEW)
endif()
if(POLICY CMP0141)
  cmake_policy(SET CMP0141 NEW)
endif()
# Prebuilt static SpiderMonkey 158.0.1 and static curl-impersonate are provided
# for windows-x64, linux-x64, linux-arm64 and android-arm64; detect before
# project() so vcpkg manifest features match the chosen options.
set(_ais2api_default_spidermonkey OFF)
if(DEFINED VCPKG_TARGET_TRIPLET AND NOT VCPKG_TARGET_TRIPLET STREQUAL "")
  if(VCPKG_TARGET_TRIPLET MATCHES "^(x64-windows|x64-linux|arm64-linux|arm64-android)")
    set(_ais2api_default_spidermonkey ON)
  endif()
else()
  set(_ais2api_target_sys "${CMAKE_SYSTEM_NAME}")
  if(NOT _ais2api_target_sys)
    cmake_host_system_information(RESULT _ais2api_target_sys QUERY OS_NAME)
  endif()
  set(_ais2api_target_proc "${CMAKE_SYSTEM_PROCESSOR}")
  if(NOT _ais2api_target_proc)
    cmake_host_system_information(RESULT _ais2api_target_proc QUERY OS_PLATFORM)
  endif()
  if(_ais2api_target_sys STREQUAL "Windows" AND _ais2api_target_proc MATCHES "^(AMD64|x86_64)$")
    set(_ais2api_default_spidermonkey ON)
  elseif(_ais2api_target_sys STREQUAL "Linux" AND _ais2api_target_proc MATCHES "^(x86_64|amd64|AMD64|aarch64|arm64|ARM64)$")
    set(_ais2api_default_spidermonkey ON)
  elseif(_ais2api_target_sys STREQUAL "Android" AND _ais2api_target_proc MATCHES "^(aarch64|arm64|ARM64)$")
    set(_ais2api_default_spidermonkey ON)
  endif()
  unset(_ais2api_target_sys)
  unset(_ais2api_target_proc)
endif()
option(AIS2API_SPIDERMONKEY "Build the in-process SpiderMonkey backend" ${_ais2api_default_spidermonkey})
unset(_ais2api_default_spidermonkey)
set(AIS2API_SPIDERMONKEY_DIR "" CACHE PATH "An unpacked SpiderMonkey static archive; empty downloads the pinned one")
if(AIS2API_SPIDERMONKEY)
  list(APPEND VCPKG_MANIFEST_FEATURES spidermonkey)
endif()
# The SpiderMonkey backend's network layer: static curl-impersonate with
# bssl_-prefixed BoringSSL, set to Firefox's TLS and HTTP/2 fingerprints
# (scripts/curl-impersonate.cmake). It replaces the program's libcurl.
option(AIS2API_CURL_IMPERSONATE "Use static curl-impersonate with Firefox's network fingerprints" ${AIS2API_SPIDERMONKEY})
if(AIS2API_CURL_IMPERSONATE)
  # vcpkg's libcurl is the default feature; its headers would shadow these.
  set(VCPKG_MANIFEST_NO_DEFAULT_FEATURES ON)
  list(APPEND VCPKG_MANIFEST_FEATURES curl-impersonate)
endif()
if(NOT DEFINED CMAKE_C_COMPILER_LAUNCHER AND DEFINED ENV{CMAKE_C_COMPILER_LAUNCHER} AND NOT "$ENV{CMAKE_C_COMPILER_LAUNCHER}" STREQUAL "")
  set(CMAKE_C_COMPILER_LAUNCHER "$ENV{CMAKE_C_COMPILER_LAUNCHER}" CACHE STRING "C compiler launcher")
endif()
if(NOT DEFINED CMAKE_CXX_COMPILER_LAUNCHER AND DEFINED ENV{CMAKE_CXX_COMPILER_LAUNCHER} AND NOT "$ENV{CMAKE_CXX_COMPILER_LAUNCHER}" STREQUAL "")
  set(CMAKE_CXX_COMPILER_LAUNCHER "$ENV{CMAKE_CXX_COMPILER_LAUNCHER}" CACHE STRING "C++ compiler launcher")
endif()
if(CMAKE_CXX_COMPILER_LAUNCHER MATCHES "(sccache|ccache)")
  # Embedded debug info (/Z7) keeps Debug/RelWithDebInfo MSVC compilations
  # cacheable by sccache without emitting debug sections in Release builds.
  set(CMAKE_MSVC_DEBUG_INFORMATION_FORMAT "$<$<CONFIG:Debug,RelWithDebInfo>:Embedded>" CACHE STRING "MSVC debug info format")
endif()
project(ais2api VERSION 0.4.0 LANGUAGES CXX)
if(MSVC)
  set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
endif()
set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)
option(AIS2API_SANITIZE "Enable AddressSanitizer and UndefinedBehaviorSanitizer" OFF)
# A developer bundle (scripts/build-dev.ps1) embeds the fpgen model and may
# carry Camoufox. Release archives never come from one.
option(AIS2API_DEV_BUNDLE "Build a developer bundle instead of a release build" OFF)
option(AIS2API_EMBED_FPGEN "Embed the fpgen model and runtime manifest into the binary" ${AIS2API_DEV_BUNDLE})
include(CTest)
find_package(Boost CONFIG REQUIRED COMPONENTS json)
find_package(OpenSSL REQUIRED)
find_package(SQLite3 REQUIRED)
if(TARGET SQLite3::SQLite3)
  set(AIS2API_SQLITE_TARGET SQLite3::SQLite3)
else()
  set(AIS2API_SQLITE_TARGET SQLite::SQLite3)
endif()
find_package(LibArchive REQUIRED)
find_package(Threads REQUIRED)
# vcpkg installs zstd's CMake package; Termux ships only its pkg-config file.
find_package(zstd CONFIG QUIET)
if(TARGET zstd::libzstd)
  set(AIS2API_ZSTD_TARGET zstd::libzstd)
elseif(TARGET zstd::libzstd_static)
  set(AIS2API_ZSTD_TARGET zstd::libzstd_static)
elseif(TARGET zstd::libzstd_shared)
  set(AIS2API_ZSTD_TARGET zstd::libzstd_shared)
else()
  find_package(PkgConfig REQUIRED)
  pkg_check_modules(ZSTD REQUIRED IMPORTED_TARGET libzstd)
  set(AIS2API_ZSTD_TARGET PkgConfig::ZSTD)
endif()
if(AIS2API_CURL_IMPERSONATE)
  find_package(ZLIB REQUIRED)
  include(scripts/curl-impersonate.cmake)
else()
  find_package(CURL REQUIRED)
  set(AIS2API_CURL_TARGET CURL::libcurl)
endif()
if(AIS2API_SPIDERMONKEY)
  include(scripts/spidermonkey.cmake)
endif()
# What every library here builds on: errors, JSON and file helpers.
add_library(ais2api_common STATIC src/common.cpp)
target_include_directories(ais2api_common PUBLIC include)
target_compile_definitions(ais2api_common PUBLIC BOOST_ASIO_NO_DEPRECATED BOOST_BEAST_USE_STD_STRING_VIEW)
target_compile_definitions(ais2api_common PRIVATE AIS2API_VERSION="${PROJECT_VERSION}")
target_link_libraries(ais2api_common PUBLIC Boost::json Boost::headers OpenSSL::Crypto Threads::Threads)
if(WIN32)
  target_compile_definitions(ais2api_common PUBLIC _WIN32_WINNT=0x0A00 WIN32_LEAN_AND_MEAN NOMINMAX)
  target_link_libraries(ais2api_common PUBLIC advapi32)
endif()
if(MSVC)
  target_compile_options(ais2api_common PUBLIC /utf-8 /W4 /permissive- /EHsc)
else()
  target_compile_options(ais2api_common PRIVATE -Wall -Wextra -Wpedantic)
endif()
if(ANDROID AND CMAKE_CXX_COMPILER_ID MATCHES "Clang")
  # Android NDK r27 (LLVM 18 libc++) gates C++20 <stop_token> and std::jthread behind -fexperimental-library.
  # --driver-mode=g++ keeps C++ stdlib linkage intact even when Windows Ninja invokes clang++.exe via an 8.3 short path.
  target_compile_options(ais2api_common PUBLIC -fexperimental-library)
  target_link_options(ais2api_common PUBLIC --driver-mode=g++ -fexperimental-library)
endif()
if(AIS2API_SANITIZE AND NOT MSVC)
  target_compile_options(ais2api_common PUBLIC -fsanitize=address,undefined -fno-omit-frame-pointer)
  target_link_options(ais2api_common PUBLIC -fsanitize=address,undefined)
endif()
# The WebDriver BiDi client: browser/bidi.hpp and json_text.hpp, header-only.
add_library(ais2api_bidi INTERFACE)
target_link_libraries(ais2api_bidi INTERFACE ais2api_common)
add_subdirectory(waa)
# Isolate the generated WebUI bundle so ais2api_core compiles in parallel with WebUI builds.
add_library(ais2api_webui_assets STATIC src/webui.cpp)
target_link_libraries(ais2api_webui_assets PRIVATE ais2api_common)
if(NOT MSVC)
  target_compile_options(ais2api_webui_assets PRIVATE -Wall -Wextra -Wpedantic)
endif()
add_library(ais2api_core src/config.cpp src/store.cpp src/pricing.cpp src/cookie_import.cpp src/schema.cpp src/protocol.cpp src/responses.cpp src/browser.cpp src/browser_process.cpp src/camoufox.cpp src/backend_router.cpp src/fpgen.cpp src/firefox_identity.cpp src/runtime.cpp src/setup.cpp src/download.cpp src/server.cpp src/control.cpp src/management.cpp src/diagnostics.cpp src/logs.cpp src/console.cpp src/log_sources.cpp src/region.cpp src/vault.cpp src/acp_server.cpp)
set(browser_bridge_inc "${CMAKE_CURRENT_BINARY_DIR}/generated/browser_bridge.inc")
target_sources(ais2api_core PRIVATE src/price_service.cpp src/usage.cpp src/continuation.cpp src/browser_generation.cpp src/firefox_http.cpp src/spidermonkey_page.cpp
  src/tokenizer.cpp src/anthropic.cpp src/tier_quota.cpp src/quota_service.cpp src/proxy_pool.cpp)
# The SpiderMonkey backend itself only exists in a build with the engine.
if(AIS2API_SPIDERMONKEY)
  target_sources(ais2api_core PRIVATE src/spidermonkey.cpp)
endif()
add_custom_command(OUTPUT "${browser_bridge_inc}"
  COMMAND "${CMAKE_COMMAND}" "-DSOURCE=${CMAKE_CURRENT_SOURCE_DIR}/browser/bridge.js"
    "-DOUTPUT=${browser_bridge_inc}" -P "${CMAKE_CURRENT_SOURCE_DIR}/scripts/embed-browser.cmake"
  DEPENDS browser/bridge.js scripts/embed-browser.cmake VERBATIM)
target_sources(ais2api_core PRIVATE "${browser_bridge_inc}")
set(pricing_snapshot_inc "${CMAKE_CURRENT_BINARY_DIR}/generated/pricing_snapshot.inc")
add_custom_command(OUTPUT "${pricing_snapshot_inc}"
  COMMAND "${CMAKE_COMMAND}" "-DSOURCE=${CMAKE_CURRENT_SOURCE_DIR}/pricing/gemini.json"
    "-DOUTPUT=${pricing_snapshot_inc}" -P "${CMAKE_CURRENT_SOURCE_DIR}/scripts/embed-pricing.cmake"
  DEPENDS pricing/gemini.json scripts/embed-pricing.cmake VERBATIM)
target_sources(ais2api_core PRIVATE "${pricing_snapshot_inc}")
set(quota_snapshot_inc "${CMAKE_CURRENT_BINARY_DIR}/generated/quota_snapshot.inc")
add_custom_command(OUTPUT "${quota_snapshot_inc}"
  COMMAND "${CMAKE_COMMAND}" "-DSOURCE=${CMAKE_CURRENT_SOURCE_DIR}/quotas/aistudio.json"
    "-DOUTPUT=${quota_snapshot_inc}" "-DSYMBOL=embedded_quota_bytes"
    -P "${CMAKE_CURRENT_SOURCE_DIR}/scripts/embed-pricing.cmake"
  DEPENDS quotas/aistudio.json scripts/embed-pricing.cmake VERBATIM)
target_sources(ais2api_core PRIVATE "${quota_snapshot_inc}")
set(gemma4_tokenizer_inc "${CMAKE_CURRENT_BINARY_DIR}/generated/gemma4_tokenizer.inc")
add_custom_command(OUTPUT "${gemma4_tokenizer_inc}"
  COMMAND "${CMAKE_COMMAND}" "-DSOURCE=${CMAKE_CURRENT_SOURCE_DIR}/third_party/gemma4-tokenizer/gemma4-bpe.zst"
    "-DOUTPUT=${gemma4_tokenizer_inc}" -P "${CMAKE_CURRENT_SOURCE_DIR}/scripts/embed-tokenizer.cmake"
  DEPENDS third_party/gemma4-tokenizer/gemma4-bpe.zst scripts/embed-tokenizer.cmake VERBATIM)
target_sources(ais2api_core PRIVATE "${gemma4_tokenizer_inc}")
set(camoufox_catalog_inc "${CMAKE_CURRENT_BINARY_DIR}/generated/camoufox_catalog.inc")
file(GLOB camoufox_catalog_files CONFIGURE_DEPENDS browser/camoufox/*.json)
add_custom_command(OUTPUT "${camoufox_catalog_inc}"
  COMMAND "${CMAKE_COMMAND}" "-DSOURCE_DIR=${CMAKE_CURRENT_SOURCE_DIR}/browser/camoufox"
    "-DOUTPUT=${camoufox_catalog_inc}" -P "${CMAKE_CURRENT_SOURCE_DIR}/scripts/embed-camoufox.cmake"
  DEPENDS ${camoufox_catalog_files} scripts/embed-camoufox.cmake VERBATIM)
target_sources(ais2api_core PRIVATE "${camoufox_catalog_inc}")
if(AIS2API_EMBED_FPGEN)
  set(AIS2API_FPGEN_MODEL_DIR "" CACHE PATH "The fpgen model files runtime-manifest.json pins, embedded when AIS2API_EMBED_FPGEN is ON")
  if(NOT AIS2API_FPGEN_MODEL_DIR)
    message(FATAL_ERROR "AIS2API_EMBED_FPGEN embeds the fpgen model: set AIS2API_FPGEN_MODEL_DIR (scripts/build-dev.ps1 does)")
  endif()
  get_filename_component(fpgen_model_dir "${AIS2API_FPGEN_MODEL_DIR}" ABSOLUTE)
  set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS runtime-manifest.json)
  file(READ runtime-manifest.json runtime_manifest)
  string(JSON fpgen_file_count LENGTH "${runtime_manifest}" fpgen_model file_sha256)
  math(EXPR fpgen_last "${fpgen_file_count} - 1")
  set(fpgen_model_files "")
  foreach(index RANGE ${fpgen_last})
    string(JSON name MEMBER "${runtime_manifest}" fpgen_model file_sha256 ${index})
    list(APPEND fpgen_model_files "${fpgen_model_dir}/${name}")
  endforeach()
  set(fpgen_model_inc "${CMAKE_CURRENT_BINARY_DIR}/generated/fpgen_model.inc")
  add_custom_command(OUTPUT "${fpgen_model_inc}"
    COMMAND "${CMAKE_COMMAND}" "-DMODEL_DIR=${fpgen_model_dir}"
      "-DMANIFEST=${CMAKE_CURRENT_SOURCE_DIR}/runtime-manifest.json"
      "-DOUTPUT=${fpgen_model_inc}" -P "${CMAKE_CURRENT_SOURCE_DIR}/scripts/embed-fpgen.cmake"
    DEPENDS ${fpgen_model_files} runtime-manifest.json scripts/embed-fpgen.cmake VERBATIM)
  target_sources(ais2api_core PRIVATE "${fpgen_model_inc}")
  set(runtime_manifest_inc "${CMAKE_CURRENT_BINARY_DIR}/generated/runtime_manifest.inc")
  add_custom_command(OUTPUT "${runtime_manifest_inc}"
    COMMAND "${CMAKE_COMMAND}" "-DSOURCE=${CMAKE_CURRENT_SOURCE_DIR}/runtime-manifest.json"
      "-DOUTPUT=${runtime_manifest_inc}" "-DSYMBOL=embedded_runtime_manifest_bytes"
      -P "${CMAKE_CURRENT_SOURCE_DIR}/scripts/embed-pricing.cmake"
    DEPENDS runtime-manifest.json scripts/embed-pricing.cmake VERBATIM)
  target_sources(ais2api_core PRIVATE "${runtime_manifest_inc}")
endif()
target_include_directories(ais2api_core PRIVATE "${CMAKE_CURRENT_BINARY_DIR}/generated")
include(scripts/webui.cmake)
target_compile_definitions(ais2api_core PRIVATE AIS2API_SOURCE_DIR="${CMAKE_CURRENT_SOURCE_DIR}")
if(AIS2API_EMBED_FPGEN)
  target_compile_definitions(ais2api_core PUBLIC AIS2API_EMBED_FPGEN)
endif()
if(AIS2API_DEV_BUNDLE)
  target_compile_definitions(ais2api_core PUBLIC AIS2API_DEV_BUNDLE)
endif()
target_link_libraries(ais2api_core PUBLIC ais2api_common ais2api_bidi ais2api_waa ${AIS2API_CURL_TARGET} ${AIS2API_SQLITE_TARGET} LibArchive::LibArchive ${AIS2API_ZSTD_TARGET})
target_link_libraries(ais2api_core PRIVATE ais2api_webui_assets)
if(WIN32)
  target_link_libraries(ais2api_core PUBLIC ws2_32 mswsock userenv bcrypt)
endif()
if(MSVC)
  target_compile_options(ais2api_core PRIVATE /bigobj)
else()
  target_compile_options(ais2api_core PRIVATE -Wall -Wextra -Wpedantic)
endif()
add_executable(ais2api src/main.cpp)
target_link_libraries(ais2api PRIVATE ais2api_core)
if(NOT MSVC)
  # The prebuilt SpiderMonkey archives carry DWARF several times the size of
  # their code. Release executables keep their symbols but not that.
  target_link_options(ais2api PRIVATE "$<$<CONFIG:Release,MinSizeRel>:LINKER:--strip-debug>")
endif()
if(ANDROID)
  # Android 15+ devices with 16 KB kernels require PT_LOAD segments aligned to 0x4000.
  target_link_options(ais2api PRIVATE "LINKER:-z,max-page-size=16384")
endif()
file(MAKE_DIRECTORY "${CMAKE_CURRENT_BINARY_DIR}/userscript")
configure_file(userscript/ais2api-cookie.user.js userscript/ais2api-cookie.user.js COPYONLY)
if(MSVC)
  set_property(TARGET ais2api PROPERTY MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
endif()
# Precompiled headers speed up clean uncached builds, while compiler caches
# (sccache/ccache) achieve near-100% test TU reuse when PCH is disabled.
set(_ais2api_default_test_pch ON)
if(CMAKE_CXX_COMPILER_LAUNCHER MATCHES "(sccache|ccache)")
  set(_ais2api_default_test_pch OFF)
endif()
option(AIS2API_TEST_PCH "Use precompiled headers for ais2api_tests" ${_ais2api_default_test_pch})
unset(_ais2api_default_test_pch)
set(AIS2API_TEST_SHARDS "4" CACHE STRING "Number of Catch2 test shards registered with CTest")
set(AIS2API_TEST_RNG_SEED "" CACHE STRING
  "Catch2 --rng-seed shared by all CTest shards; empty picks a new seed at each configure")
if(BUILD_TESTING)
  find_package(Catch2 3 CONFIG REQUIRED)
  file(GLOB TEST_SOURCES CONFIGURE_DEPENDS tests/test_*.cpp)
  add_executable(ais2api_tests ${TEST_SOURCES})
  target_link_libraries(ais2api_tests PRIVATE ais2api_core Catch2::Catch2WithMain OpenSSL::SSL)
  if(AIS2API_TEST_PCH)
    target_precompile_headers(ais2api_tests PRIVATE <catch2/catch_test_macros.hpp>)
  endif()
  target_compile_definitions(ais2api_tests PRIVATE AIS2API_SOURCE_DIR="${CMAKE_CURRENT_SOURCE_DIR}"
    AIS2API_EXPECTED_VERSION="${PROJECT_VERSION}")
  if(MSVC)
    set_property(TARGET ais2api_tests PROPERTY MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
  endif()
  if(AIS2API_CURL_IMPERSONATE)
    # The fingerprint tests decode the HTTP/2 headers the client sends.
    target_link_libraries(ais2api_tests PRIVATE ${AIS2API_NGHTTP2_TARGET})
  endif()
  if(AIS2API_TEST_SHARDS GREATER 1)
    # Catch2 shuffles (its default --order rand) before taking a shard, so all
    # shards must shuffle with one seed: per-process seeds overlap and skip tests.
    set(_ais2api_test_seed "${AIS2API_TEST_RNG_SEED}")
    if(_ais2api_test_seed STREQUAL "")
      string(RANDOM LENGTH 8 ALPHABET "0123456789abcdef" _ais2api_test_seed)
      set(_ais2api_test_seed "0x${_ais2api_test_seed}")
    endif()
    math(EXPR _ais2api_last_shard "${AIS2API_TEST_SHARDS} - 1")
    foreach(_ais2api_shard RANGE 0 ${_ais2api_last_shard})
      math(EXPR _ais2api_shard_label "${_ais2api_shard} + 1")
      add_test(NAME "unit-${_ais2api_shard_label}"
        COMMAND ais2api_tests --order rand --rng-seed "${_ais2api_test_seed}"
          --shard-count "${AIS2API_TEST_SHARDS}" --shard-index "${_ais2api_shard}")
    endforeach()
    unset(_ais2api_test_seed)
    unset(_ais2api_last_shard)
    unset(_ais2api_shard)
    unset(_ais2api_shard_label)
  else()
    add_test(NAME unit COMMAND ais2api_tests)
  endif()
  # ais2api_common, ais2api_bidi and ais2api_waa stay free of the service.
  add_test(NAME layering COMMAND "${CMAKE_COMMAND}" "-DSOURCE_DIR=${CMAKE_CURRENT_SOURCE_DIR}"
    -P "${CMAKE_CURRENT_SOURCE_DIR}/scripts/check-layering.cmake")
endif()
install(TARGETS ais2api RUNTIME DESTINATION bin)
if(AIS2API_CURL_IMPERSONATE)
  install(FILES ${AIS2API_CURL_IMPERSONATE_LICENSES} DESTINATION share/doc/ais2api/licenses/curl-impersonate)
endif()
if(AIS2API_SPIDERMONKEY)
  install(FILES ${AIS2API_SPIDERMONKEY_LICENSES} DESTINATION share/doc/ais2api/licenses/spidermonkey)
  install(FILES licenses/ada-url/LICENSE-MIT licenses/ada-url/LICENSE-APACHE
    DESTINATION share/doc/ais2api/licenses/ada-url)
endif()
install(FILES browser/bridge.js DESTINATION bin/browser)
install(FILES userscript/ais2api-cookie.user.js DESTINATION bin/userscript)
install(FILES runtime-manifest.json DESTINATION bin)
install(DIRECTORY schemas DESTINATION share/ais2api)
# One-click launchers at the archive root, beside bin/ and share/.
if(WIN32)
  install(FILES launcher/start.cmd DESTINATION .)
  install(FILES launcher/start-messages.txt DESTINATION share/ais2api)
else()
  install(PROGRAMS launcher/start.sh DESTINATION .)
endif()
include(scripts/camoufox-bundle.cmake)

# Optional developer fuzzing. This block does not change normal builds.
option(AIS2API_BUILD_FUZZER "Build the LLVM libFuzzer wire-parser harness" OFF)
if(AIS2API_BUILD_FUZZER)
  if(NOT CMAKE_CXX_COMPILER_ID STREQUAL "Clang" OR MSVC OR NOT CMAKE_SYSTEM_NAME STREQUAL "Linux")
    message(FATAL_ERROR "AIS2API_BUILD_FUZZER requires desktop Linux Clang")
  endif()
  if(NOT AIS2API_SANITIZE)
    message(FATAL_ERROR "Enable AIS2API_SANITIZE with AIS2API_BUILD_FUZZER")
  endif()
  target_compile_options(ais2api_core PRIVATE -fsanitize=fuzzer-no-link)
  add_executable(ais2api_fuzz_wire tests/fuzz_wire.cpp)
  target_link_libraries(ais2api_fuzz_wire PRIVATE ais2api_core)
  target_compile_options(ais2api_fuzz_wire PRIVATE -fsanitize=fuzzer,address,undefined)
  target_link_options(ais2api_fuzz_wire PRIVATE -fsanitize=fuzzer,address,undefined)
endif()

# Runtime archives use the same explicitly installed files as `cmake --install`.
install(FILES LICENSE docs/platforms.md DESTINATION share/doc/ais2api)
install(FILES NOTICE THIRD_PARTY_NOTICES.md SOURCE_OFFER.md docs/github-publishing.md DESTINATION share/doc/ais2api)
install(FILES licenses/fpgen-LICENSE.txt licenses/camoufox-launcher-LICENSE.txt licenses/AIStudio2API-LICENSE.txt
  licenses/gemma4-tokenizer-LICENSE.txt
  DESTINATION share/doc/ais2api/licenses)
install(DIRECTORY licenses/client DESTINATION share/doc/ais2api/licenses)
install(FILES docs/README.md docs/getting-started.md docs/clients.md docs/client.md docs/configuration.md docs/troubleshooting.md
              docs/cli.md docs/protocol.md docs/responses.md docs/true-role.md docs/browser.md
              docs/validation.md docs/performance.md docs/roadmap.md docs/security-review.md
              docs/userscript.md docs/management-api.md docs/webui.md docs/docker.md
              docs/firefox-backends.md docs/quotas.md DESTINATION share/doc/ais2api)
install(DIRECTORY docs/reports DESTINATION share/doc/ais2api)
if(DEFINED VCPKG_INSTALLED_DIR AND DEFINED VCPKG_TARGET_TRIPLET)
  install(DIRECTORY "${VCPKG_INSTALLED_DIR}/${VCPKG_TARGET_TRIPLET}/share/"
    DESTINATION share/licenses/ais2api-dependencies
    FILES_MATCHING PATTERN copyright)
endif()
set(CPACK_PACKAGE_NAME "ais2api")
set(CPACK_PACKAGE_VENDOR "Mana Nekoha (mananekoha114)")
set(CPACK_PACKAGE_DESCRIPTION_SUMMARY "Native local AI Studio API gateway")
set(CPACK_PACKAGE_VERSION "${PROJECT_VERSION}")
set(CPACK_RESOURCE_FILE_LICENSE "${CMAKE_CURRENT_SOURCE_DIR}/LICENSE")
set(CPACK_PACKAGE_FILE_NAME "ais2api-${PROJECT_VERSION}-${CMAKE_SYSTEM_NAME}-${CMAKE_SYSTEM_PROCESSOR}")
if(AIS2API_DEV_BUNDLE)
  string(APPEND CPACK_PACKAGE_FILE_NAME "-Dev")
endif()
set(CPACK_PACKAGE_DIRECTORY "${CMAKE_BINARY_DIR}/packages")
set(CPACK_PACKAGE_CHECKSUM SHA256)
set(CPACK_MONOLITHIC_INSTALL ON)
set(CPACK_INCLUDE_TOPLEVEL_DIRECTORY ON)
set(CPACK_VERBATIM_VARIABLES ON)
if(WIN32)
  set(CPACK_GENERATOR "ZIP")
else()
  set(CPACK_GENERATOR "TGZ")
endif()
include(CPack)
# CPack otherwise adds a whole-working-tree source archive target. Ship only the
# explicit runtime install list; never accidentally package local account files.
file(REMOVE "${CMAKE_CURRENT_BINARY_DIR}/CPackSourceConfig.cmake")

# Developer-only offline audit tools; excluded from install/package rules.
option(AIS2API_BUILD_PROTOCOL_PROBE "Build the offline request normalization probe" OFF)
if(AIS2API_BUILD_PROTOCOL_PROBE)
  add_executable(ais2api_protocol_probe tests/protocol_probe.cpp)
  target_link_libraries(ais2api_protocol_probe PRIVATE ais2api_core)
  if(MSVC)
    set_property(TARGET ais2api_protocol_probe PROPERTY MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
  endif()
endif()

option(AIS2API_BUILD_WAA_EXPERIMENT "Build the P3 WAA proof experiment (needs AIS2API_SPIDERMONKEY)" OFF)
if(AIS2API_BUILD_WAA_EXPERIMENT)
  if(NOT AIS2API_SPIDERMONKEY)
    message(FATAL_ERROR "AIS2API_BUILD_WAA_EXPERIMENT needs AIS2API_SPIDERMONKEY")
  endif()
  add_executable(ais2api_waa_experiment tools/waa_experiment.cpp)
  target_link_libraries(ais2api_waa_experiment PRIVATE ais2api_core)
endif()

option(AIS2API_BUILD_SHAPE_COLLECTOR "Build the shape table collector for tools/shape (Camoufox)" OFF)
if(AIS2API_BUILD_SHAPE_COLLECTOR)
  add_executable(ais2api_shape_collect tools/shape_collect.cpp)
  target_link_libraries(ais2api_shape_collect PRIVATE ais2api_core)
endif()

option(AIS2API_BUILD_REPLAY "Build the synthetic loopback HTTP replay tool" OFF)
if(AIS2API_BUILD_REPLAY)
  add_executable(ais2api_replay tools/replay.cpp)
  target_link_libraries(ais2api_replay PRIVATE ais2api_core)
  if(WIN32)
    target_link_libraries(ais2api_replay PRIVATE psapi)
  endif()
endif()
