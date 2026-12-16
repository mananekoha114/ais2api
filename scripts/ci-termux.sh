#!/bin/sh
# Copyright (c) 2026 ais2api contributors
# SPDX-License-Identifier: MPL-2.0
# Runs only in the disposable Termux CI container; never installs phone packages.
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
# The Termux app preloads termux-exec so shebangs such as #!/usr/bin/env node
# (npm package binaries) resolve inside the prefix; the container does not.
export LD_PRELOAD="$PREFIX/lib/libtermux-exec-ld-preload.so"
test -f "$LD_PRELOAD"
# A fresh container must have a coherent package set from the rolling repository.
apt-get update
apt-get upgrade -y -o Dpkg::Options::=--force-confnew
pkg install -y clang cmake ninja git curl pkg-config boost boost-headers libnghttp2 openssl libarchive libsqlite zlib zstd xz-utils python tar nodejs npm ccache
python -m unittest discover -s tests -p test_portable_smoke.py
# Persist compiled third-party deps (ada-url, Catch2) and ccache objects when CI mounts /cache.
if [ -d /cache ] && [ -w /cache ]; then
  mkdir -p /cache/deps /cache/ccache /cache/npm
  # Termux runs with umask 0077; make cached files readable by the CI host before saving.
  trap 'chmod -R a+rX /cache 2>/dev/null || true' EXIT
  export AIS2API_TERMUX_DEPS_DIR=/cache/deps
  export CCACHE_DIR=/cache/ccache
  export CCACHE_MAXSIZE=400M
  export CMAKE_C_COMPILER_LAUNCHER=ccache
  export CMAKE_CXX_COMPILER_LAUNCHER=ccache
  export npm_config_cache=/cache/npm
fi
# libc++ supplies syncstream declarations through its experimental feature gate.
CC=clang CXX=clang++ CXXFLAGS=-fexperimental-library sh scripts/build.sh termux --webui --jobs "$(nproc)"
if command -v ccache >/dev/null 2>&1; then
  ccache -s || true
fi
python tests/cli_smoke.py --exe build/termux/install/bin/ais2api
python tests/portable_smoke.py --exe build/termux/install/bin/ais2api --require-webui
# The archive is packed from the install tree, so the launcher runs in a copy.
launcher_smoke=$(mktemp -d)
cp -R build/termux/install "$launcher_smoke/ais2api"
sh "$launcher_smoke/ais2api/start.sh" --background --skip-setup --port 18460 < /dev/null
"$launcher_smoke/ais2api/bin/ais2api" stop
rm -rf "$launcher_smoke"

python - "$SOURCE_COMMIT" "$TERMUX_CI_IMAGE" <<'PY'
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tarfile

spec = importlib.util.spec_from_file_location('package_check', 'scripts/check-package.py')
checker = importlib.util.module_from_spec(spec)
spec.loader.exec_module(checker)
commit, image = sys.argv[1:]
if not re.fullmatch(r'[0-9a-f]{40}', commit) or not re.fullmatch(r'termux/termux-docker@sha256:[0-9a-f]{64}', image):
    raise ValueError('invalid_build_provenance')
prefix = Path(checker.TERMUX_PREFIX)
stage = Path('build/termux/install')
packages = {}
listing = subprocess.check_output(['dpkg-query', '-W', '-f', '${Package}\t${Version}\t${Architecture}\t${Status}\n'], text=True)
for line in listing.splitlines():
    name, version, architecture, status = line.split('\t', 3)
    if status == 'install ok installed':
        packages[name] = {'version': version, 'architecture': architecture}

def owner(path):
    result = subprocess.check_output(['dpkg-query', '-S', str(path)], text=True).splitlines()
    if len(result) != 1:
        raise ValueError('ambiguous_dependency_owner')
    name = result[0].split(': ', 1)[0]
    if name not in packages:
        raise ValueError('unknown_dependency_owner')
    return name

def cmake_cache(path):
    entries = {}
    for line in path.read_text(encoding='utf-8').splitlines():
        if not line or line.startswith(('#', '//')) or '=' not in line:
            continue
        left, value = line.split('=', 1)
        entries[left.split(':', 1)[0]] = value
    return entries

def license_inventory(subdir):
    folder = stage / 'share/doc/ais2api/licenses' / subdir
    if not folder.is_dir():
        raise ValueError(f'missing_{subdir}_licenses')
    files = sorted(item.relative_to(stage).as_posix() for item in folder.iterdir() if item.is_file())
    if not files:
        raise ValueError(f'empty_{subdir}_licenses')
    return files

def prebuilt_provenance(directory, subdir):
    info = json.loads((directory / 'BUILDINFO.json').read_bytes())
    archives = {
        rel: hashlib.sha256((directory / rel).read_bytes()).hexdigest()
        for rel in info['link']
        if rel.startswith('lib/')
    }
    if not archives:
        raise ValueError(f'missing_{subdir}_static_archives')
    marker = directory / '.ais2api-unpacked'
    digest = (marker.read_text(encoding='ascii').strip() if marker.is_file()
              else hashlib.sha256(json.dumps(archives, sort_keys=True).encode('ascii')).hexdigest())
    return info, digest, archives, license_inventory(subdir)

executable = checker.elf_runtime((stage / 'bin/ais2api').read_bytes())
direct_needed = {checker.termux_soname(item) for item in executable['needed']}
if any(name.startswith(('libcurl.', 'libmozjs')) for name in direct_needed):
    raise ValueError('unexpected_dynamic_spidermonkey_or_curl_dependency')
libraries = {}
pending = list(executable['needed'])
while pending:
    name = checker.termux_soname(pending.pop())
    if name in libraries:
        continue
    if name in checker.ANDROID_LIBRARIES:
        libraries[name] = {'provider': 'android-system'}
        continue
    library = prefix / 'lib' / name
    package = owner(library)
    needed = checker.elf_runtime(library.read_bytes())['needed']
    libraries[name] = {'provider': 'termux', 'package': package,
                       'needed': [checker.termux_soname(item) for item in needed]}
    pending.extend(needed)

experimental = prefix / 'lib/libc++experimental.a'
static_components = {'libc++experimental.a': {
    'package': owner(experimental),
    'sha256': hashlib.sha256(experimental.read_bytes()).hexdigest(),
}}
cache = cmake_cache(Path('build/termux/CMakeCache.txt'))
if cache.get('AIS2API_SPIDERMONKEY') == 'ON':
    deps_root = Path(os.environ.get('AIS2API_TERMUX_DEPS_DIR') or 'build/deps')
    ada_tarball = deps_root / 'ada-4.0.0.tar.gz'
    ada_archive = deps_root / 'ada-install/lib/libada.a'
    static_components['ada-url'] = {
        'provider': 'source-archive',
        'version': '4.0.0',
        'source_sha512': hashlib.sha512(ada_tarball.read_bytes()).hexdigest(),
        'sha256': hashlib.sha256(ada_archive.read_bytes()).hexdigest(),
        'license_files': license_inventory('ada-url'),
    }
    sm_info, sm_sha, sm_archives, sm_licenses = prebuilt_provenance(
        Path(cache['AIS2API_RESOLVED_SPIDERMONKEY_DIR']), 'spidermonkey')
    static_components['spidermonkey'] = {
        'provider': 'prebuilt-archive',
        'version': sm_info['spidermonkey'],
        'sha256': sm_sha,
        'archives': sm_archives,
        'license_files': sm_licenses,
    }
if cache.get('AIS2API_CURL_IMPERSONATE') == 'ON':
    ci_info, ci_sha, ci_archives, ci_licenses = prebuilt_provenance(
        Path(cache['AIS2API_RESOLVED_CURL_IMPERSONATE_DIR']), 'curl-impersonate')
    static_components['curl-impersonate'] = {
        'provider': 'prebuilt-archive',
        'version': ci_info['version'],
        'boringssl_prefix': ci_info['boringssl_prefix'],
        'sha256': ci_sha,
        'archives': ci_archives,
        'license_files': ci_licenses,
    }
# Ship notices only for code inside the executable and for the packages providing
# its runtime libraries; check-package.py requires this same set. Boost's notice
# also covers its headers. Build-only tools in the container are not distributed.
notice_packages = set(checker.TERMUX_EMBEDDED_NOTICES)
notice_packages.add(static_components['libc++experimental.a']['package'])
notice_packages.update(item['package'] for item in libraries.values() if item['provider'] == 'termux')
notices = {}
for package in sorted(notice_packages):
    source = prefix / 'share/doc' / package / 'copyright'
    if source.is_file():
        destination = stage / 'share/licenses/ais2api-dependencies' / package / 'copyright'
        destination.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(source, destination)
        notices[package] = 'included'
    else:
        notices[package] = 'external-system-package'
for component_name, component_entry in static_components.items():
    if 'provider' in component_entry:
        notices[component_name] = 'included'
metadata = {
    'schema_version': 1, 'target': 'termux-aarch64',
    'source_commit': commit, 'container_image': image,
    'compiler': subprocess.check_output(['clang++', '--version'], text=True).strip(),
    'packages': packages, 'executable': executable,
    'runtime_libraries': libraries, 'static_components': static_components,
    'dependency_notices': notices,
}
destination = stage / 'share/ais2api/termux-build.json'
destination.write_text(json.dumps(metadata, indent=2, sort_keys=True) + '\n', encoding='utf-8')
archive = Path('/out') / f'ais2api-termux-aarch64-{commit}.tar.gz'
if archive.exists() or Path(str(archive) + '.sha256').exists():
    raise ValueError('refusing_to_overwrite_existing_artifact')
with tarfile.open(archive, 'w:gz') as output:
    output.add(stage, arcname='ais2api-termux-aarch64')
with archive.open('rb') as source:
    digest = hashlib.file_digest(source, 'sha256').hexdigest()
Path(str(archive) + '.sha256').write_text(f'{digest}  {archive.name}\n', encoding='ascii')
checker.check(archive, target='termux-aarch64')
print('Termux runtime and dependency metadata staged; no accounts or browser bundled.')
PY
