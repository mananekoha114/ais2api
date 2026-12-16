#!/bin/sh
# Copyright (c) 2026 Mana Nekoha (mananekoha114)
# SPDX-License-Identifier: MPL-2.0
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.

# Runs only in the disposable Termux CI container: builds ais2api, lets setup
# create the proot container and install Camoufox in it, and runs the hidden
# Camoufox runtime tests through proot. Only local pages are opened: no
# account, cookie or Google request.
set -eu
[ "${AIS2API_TERMUX_CI:-}" = 1 ] && [ -f /input/source.tar ] && [ -d /out ] || {
  echo 'Run this entry point inside the isolated Termux CI container.' >&2
  exit 2
}
[ "${PREFIX:-}" = /data/data/com.termux/files/usr ] && [ "$(uname -m)" = aarch64 ] || {
  echo 'Expected the standard ARM64 Termux prefix.' >&2
  exit 2
}
project=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
cd "$project"
export DEBIAN_FRONTEND=noninteractive
# The Termux app preloads termux-exec; the container does not.
export LD_PRELOAD="$PREFIX/lib/libtermux-exec-ld-preload.so"
test -f "$LD_PRELOAD"
apt-get update
apt-get upgrade -y -o Dpkg::Options::=--force-confnew
pkg install -y clang cmake ninja git curl pkg-config boost boost-headers libnghttp2 openssl libarchive libsqlite zlib zstd xz-utils python tar ccache
if [ -d /cache ] && [ -w /cache ]; then
  mkdir -p /cache/deps /cache/ccache
  export AIS2API_TERMUX_DEPS_DIR=/cache/deps
  export CCACHE_DIR=/cache/ccache
  export CCACHE_MAXSIZE=400M
  export CMAKE_C_COMPILER_LAUNCHER=ccache
  export CMAKE_CXX_COMPILER_LAUNCHER=ccache
fi
# libc++ supplies syncstream declarations through its experimental feature gate.
CC=clang CXX=clang++ CXXFLAGS=-fexperimental-library sh scripts/build.sh termux --jobs "$(nproc)"

data="$HOME/camoufox-data"
config="$HOME/camoufox-config.json"
run() { AIS2API_DATA_DIR="$data" build/termux/ais2api "$@" --config "$config"; }
keep_logs() {
  mkdir -p /out/logs
  cp -R "$data/logs/." /out/logs/ 2>/dev/null || true
  chmod -R a+rX /cache 2>/dev/null || true
}
trap keep_logs EXIT
# A native build with SpiderMonkey runs "auto" accounts in-process, so setup
# prepares Camoufox only when asked for it, as a user choosing it would.
# Without the container, setup asks before it creates anything.
if run setup --backend camoufox > /out/refused.json 2>&1; then
  echo 'setup created the container without --yes' >&2
  exit 1
fi
grep -q system_confirmation_required /out/refused.json
run setup --backend camoufox --yes > /out/setup.json
run doctor > /out/doctor.json
python - /out/setup.json /out/doctor.json > "$HOME/camoufox-paths" <<'EOF'
import json, sys
setup, doctor = (json.load(open(path, encoding='utf-8')) for path in sys.argv[1:3])
camoufox = setup['camoufox']
print(json.dumps({'system_packages': setup.get('system_packages'), 'version': camoufox['version'],
                  'page': camoufox['browser_verification']['page']}, indent=1), file=sys.stderr)
assert setup['system_packages']['status'] == 'installed', setup['system_packages']
assert camoufox['source'] == 'setup', camoufox
# The fpgen model setup installed for Camoufox also readies SpiderMonkey,
# which "auto" accounts need here.
assert doctor['backends_needed'] == ['spidermonkey'] and doctor['browser_exists'] is True, doctor
print(camoufox['executable'])
print(setup['fpgen_model']['directory'])
EOF
# Ready now: a second setup asks for nothing and installs nothing.
run setup --backend camoufox > /out/again.json
grep -q '"system_packages":{"status":"ready"' /out/again.json
grep -q '"installed_now":false' /out/again.json
AIS2API_TEST_CAMOUFOX=$(sed -n 1p "$HOME/camoufox-paths") AIS2API_TEST_FPGEN_MODEL=$(sed -n 2p "$HOME/camoufox-paths") \
  build/termux/ais2api_tests '[.camoufox-runtime]'
