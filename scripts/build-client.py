#!/usr/bin/env python3
# Copyright (c) 2026 Mana Nekoha (mananekoha114)
# SPDX-License-Identifier: MPL-2.0
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.
"""Unified cross-platform packager for ais2api-client (4 platforms, 10 artifacts)."""
from __future__ import annotations

import argparse
import base64
import concurrent.futures
import hashlib
import json
import os
from pathlib import Path
import platform as py_platform
import re
import secrets
import shutil
import stat
import subprocess
import sys
import tarfile
import tempfile
import urllib.request
import zipfile

REPO_ROOT = Path(__file__).resolve().parent.parent
MANIFEST_PATH = REPO_ROOT / 'runtime-manifest.json'
CMAKE_PATH = REPO_ROOT / 'CMakeLists.txt'
ASSETS_DIR = REPO_ROOT / 'client' / 'assets'
INSTALLER_DIR = REPO_ROOT / 'client' / 'installer'

PLATFORM_FORMATS: dict[str, tuple[str, ...]] = {
    'windows-x64': ('7z', 'msi'),
    'linux-x64': ('targz', 'deb', 'appimage'),
    'linux-arm64': ('targz', 'deb', 'appimage'),
    'macos-arm64': ('dmg',),
    'android-arm64': ('apk',),
}

PLATFORM_RIDS: dict[str, str] = {
    'windows-x64': 'win-x64',
    'linux-x64': 'linux-x64',
    'linux-arm64': 'linux-arm64',
    'macos-arm64': 'osx-arm64',
    'android-arm64': 'android-arm64',
}

ICON_SIZES = (16, 24, 32, 48, 64, 128, 256)

STRIPPED_EXTENSIONS = {
    '.pdb', '.dbg', '.wixpdb', '.lib', '.a', '.exp', '.ilk', '.xml',
}
FORBIDDEN_NAMES = {
    '.git', '.tools', '.analysis', 'vcpkg_installed', 'data', 'dumps',
    'server-logs', '.env', 'installation.json', 'config.yaml', 'config.json',
    'config.local.json', 'credentials', 'secrets', 'cookies.json',
    'cookies.txt', 'storage_state.json', 'storage-state.json', 'service.log',
    'state.sqlite3', 'usage.sqlite3', 'portable.flag',
}


def read_canonical_version() -> str:
    text = CMAKE_PATH.read_text(encoding='utf-8')
    match = re.search(r'project\s*\(\s*ais2api\s+VERSION\s+([0-9]+\.[0-9]+\.[0-9]+)', text)
    if not match:
        raise RuntimeError(f'Unable to parse project(ais2api VERSION ...) from {CMAKE_PATH}')
    return match.group(1)


def read_manifest() -> dict:
    return json.loads(MANIFEST_PATH.read_text(encoding='utf-8'))


def verify_fpgen_model_dir(directory: Path, model_spec: dict) -> bool:
    if not directory.is_dir():
        return False
    file_hashes = model_spec.get('file_sha256')
    if not isinstance(file_hashes, dict) or not file_hashes:
        return False
    for name, expected in file_hashes.items():
        candidate = directory / name
        if not candidate.is_file():
            return False
        if sha256_file(candidate) != expected.lower():
            return False
    return True


def extract_and_verify_fpgen_archive(archive_path: Path, dest_dir: Path, model_spec: dict) -> Path:
    data = archive_path.read_bytes()
    expected_size = int(model_spec['size'])
    expected_sha256 = str(model_spec['sha256']).lower()
    if len(data) != expected_size:
        raise ValueError(f'fpgen_model_archive_size_mismatch:{len(data)}!={expected_size}')
    actual_sha256 = hashlib.sha256(data).hexdigest()
    if actual_sha256 != expected_sha256:
        raise ValueError('fpgen_model_archive_sha256_mismatch')
    file_hashes = model_spec['file_sha256']
    if dest_dir.exists():
        shutil.rmtree(dest_dir)
    dest_dir.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(archive_path, 'r') as zf:
        for name in file_hashes:
            content = zf.read(name)
            (dest_dir / name).write_bytes(content)
    if not verify_fpgen_model_dir(dest_dir, model_spec):
        shutil.rmtree(dest_dir, ignore_errors=True)
        raise ValueError('fpgen_model_file_sha256_mismatch')
    return dest_dir


def _download_url_to_file(url: str, dst: Path) -> None:
    req = urllib.request.Request(url, headers={'User-Agent': 'ais2api-build-client/1.0'})
    with urllib.request.urlopen(req, timeout=60) as resp, dst.open('wb') as out:
        shutil.copyfileobj(resp, out)


def ensure_fpgen_model_dir(*, repo_root: Path = REPO_ROOT, manifest: dict | None = None,
                           cache_root: Path | None = None, download_fn=None) -> Path:
    """Resolve or fetch & verify the pinned fpgen model directory from runtime-manifest.json."""
    spec = (manifest if manifest is not None else read_manifest())['fpgen_model']
    tag_slug = str(spec['tag']).replace('/', '-')

    local_prebuilt = repo_root / '.tools' / 'prebuilt' / 'fpgen' / tag_slug
    if verify_fpgen_model_dir(local_prebuilt, spec):
        return local_prebuilt.resolve()

    base_cache = cache_root if cache_root is not None else (repo_root / 'build' / 'client-pkg' / 'fpgen')
    cached_dir = base_cache / tag_slug
    if verify_fpgen_model_dir(cached_dir, spec):
        return cached_dir.resolve()

    base_cache.mkdir(parents=True, exist_ok=True)
    fetcher = download_fn or _download_url_to_file
    with tempfile.TemporaryDirectory(prefix='ais2api-fpgen-', dir=str(base_cache)) as td:
        archive = Path(td) / 'fpgen-model.zip'
        fetcher(str(spec['url']), archive)
        extract_and_verify_fpgen_archive(archive, cached_dir, spec)
    return cached_dir.resolve()


def detect_host_platform() -> str:
    system = py_platform.system().lower()
    machine = py_platform.machine().lower()
    if system == 'windows' and machine in {'amd64', 'x86_64'}:
        return 'windows-x64'
    if system == 'linux':
        if machine in {'x86_64', 'amd64'}:
            return 'linux-x64'
        if machine in {'aarch64', 'arm64'}:
            return 'linux-arm64'
    if system == 'darwin' and machine in {'arm64', 'aarch64'}:
        return 'macos-arm64'
    raise RuntimeError(f'Unsupported host platform auto-detection: {system}/{machine}; pass --platform')


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open('rb') as handle:
        while chunk := handle.read(1024 * 1024):
            digest.update(chunk)
    return digest.hexdigest()


def write_sha256(artifact: Path) -> Path:
    digest = sha256_file(artifact)
    out = Path(f'{artifact}.sha256')
    out.write_bytes(f'{digest}  {artifact.name}\n'.encode('utf-8'))
    return out


def run_cmd(cmd: list[str], *, cwd: Path | None = None, env: dict[str, str] | None = None,
            label: str | None = None) -> subprocess.CompletedProcess:
    shown = label or ' '.join(str(part) for part in cmd)
    print(f'==> {shown}', flush=True)
    result = subprocess.run(cmd, cwd=str(cwd) if cwd else None, env=env)
    if result.returncode != 0:
        raise RuntimeError(f'Command failed (exit {result.returncode}): {shown}')
    return result


def is_windows_host() -> bool:
    return os.name == 'nt'


def find_dotnet(*, prefer_android: bool = False, repo_root: Path = REPO_ROOT) -> str:
    env_exe = os.environ.get('DOTNET_EXE')
    if env_exe and Path(env_exe).is_file():
        return env_exe
    local_dotnet = repo_root / '.tools' / 'dotnet' / ('dotnet.exe' if is_windows_host() else 'dotnet')
    if prefer_android and local_dotnet.is_file():
        return str(local_dotnet)
    found = shutil.which('dotnet')
    if found:
        return found
    if local_dotnet.is_file():
        return str(local_dotnet)
    raise RuntimeError('dotnet SDK not found in PATH or .tools/dotnet')


def dotnet_env(dotnet_exe: str, extra: dict[str, str] | None = None, *,
               prepend_paths: list[str] | tuple[str, ...] = ()) -> dict[str, str]:
    env = os.environ.copy()
    dotnet_dir = str(Path(dotnet_exe).resolve().parent)
    env['DOTNET_ROOT'] = dotnet_dir
    env['DOTNET_MULTILEVEL_LOOKUP'] = '0'
    if extra:
        for k, v in extra.items():
            if k.upper() != 'PATH':
                env[k] = v
    prefix_parts = [dotnet_dir, *[str(p) for p in prepend_paths if p]]
    existing_path = env.get('PATH', '')
    env['PATH'] = os.pathsep.join(prefix_parts + ([existing_path] if existing_path else []))
    return env


def find_java_home(*, repo_root: Path = REPO_ROOT) -> Path | None:
    env_home = os.environ.get('JAVA_HOME')
    if env_home and Path(env_home).is_dir():
        return Path(env_home)
    local_root = repo_root / '.tools' / 'jdk-21'
    if local_root.is_dir():
        exe_name = 'keytool.exe' if is_windows_host() else 'keytool'
        if (local_root / 'bin' / exe_name).is_file():
            return local_root
        for child in sorted(local_root.iterdir()):
            if child.is_dir() and (child / 'bin' / exe_name).is_file():
                return child
    keytool = shutil.which('keytool')
    if keytool:
        return Path(keytool).resolve().parent.parent
    return None


def find_android_sdk(*, repo_root: Path = REPO_ROOT) -> Path:
    for var in ('ANDROID_HOME', 'ANDROID_SDK_ROOT'):
        val = os.environ.get(var)
        if val and Path(val).is_dir():
            return Path(val)
    local_sdk = repo_root / '.tools' / 'android-sdk'
    if local_sdk.is_dir():
        return local_sdk
    raise RuntimeError('Android SDK not found (set ANDROID_HOME or run .tools/helpers/setup-android-sdk.ps1)')


def find_android_ndk(sdk_root: Path) -> Path:
    for var in ('ANDROID_NDK_HOME', 'ANDROID_NDK_ROOT'):
        val = os.environ.get(var)
        if val and Path(val).is_dir():
            return Path(val)
    ndk_base = sdk_root / 'ndk'
    if ndk_base.is_dir():
        versions = sorted([p for p in ndk_base.iterdir() if p.is_dir()], reverse=True)
        if versions:
            return versions[0]
    raise RuntimeError(f'Android NDK not found under {ndk_base} (set ANDROID_NDK_HOME)')


def find_android_build_tool(sdk_root: Path, tool_name: str) -> Path:
    candidates = [tool_name]
    if is_windows_host():
        candidates = [f'{tool_name}.exe', f'{tool_name}.bat', tool_name]
    bt_root = sdk_root / 'build-tools'
    if bt_root.is_dir():
        for ver_dir in sorted([p for p in bt_root.iterdir() if p.is_dir()], reverse=True):
            for cand in candidates:
                full = ver_dir / cand
                if full.is_file():
                    return full
    for cand in candidates:
        found = shutil.which(cand)
        if found:
            return Path(found)
    raise RuntimeError(f'Android build tool not found: {tool_name}')


def find_7z() -> str:
    for name in ('7z', '7zz'):
        found = shutil.which(name)
        if found:
            return found
    win_default = Path(r'C:\Program Files\7-Zip\7z.exe')
    if win_default.is_file():
        return str(win_default)
    raise RuntimeError('7z executable not found in PATH or C:\\Program Files\\7-Zip\\7z.exe')


def find_wix() -> str:
    local_wix = REPO_ROOT / '.tools' / 'wix' / ('wix.exe' if is_windows_host() else 'wix')
    if local_wix.is_file():
        return str(local_wix)
    found = shutil.which('wix')
    if found:
        return found
    raise RuntimeError('WiX v5 executable not found in .tools/wix or PATH')


def should_skip_staged_file(path: Path) -> bool:
    if path.name in FORBIDDEN_NAMES:
        return True
    if path.suffix.lower() in STRIPPED_EXTENSIONS:
        return True
    if '.dSYM' in path.parts:
        return True
    return False


def copy_tree_filtered(src: Path, dst: Path, *, exclude_names: set[str] | None = None) -> None:
    exclude = exclude_names or set()
    for root, dirs, files in os.walk(src):
        rel_root = Path(root).relative_to(src)
        dirs[:] = [
            d for d in dirs
            if d not in FORBIDDEN_NAMES and d not in exclude and not d.endswith('.dSYM')
        ]
        target_dir = dst / rel_root
        target_dir.mkdir(parents=True, exist_ok=True)
        for fname in files:
            src_file = Path(root) / fname
            if fname in exclude or should_skip_staged_file(src_file):
                continue
            dst_file = target_dir / fname
            shutil.copy2(src_file, dst_file)


def ensure_client_notices(doc_root: Path) -> None:
    doc_root.mkdir(parents=True, exist_ok=True)
    for name in ('LICENSE', 'NOTICE', 'SOURCE_OFFER.md', 'THIRD_PARTY_NOTICES.md'):
        src = REPO_ROOT / name
        if src.is_file():
            shutil.copy2(src, doc_root / name)
    client_doc = REPO_ROOT / 'docs' / 'client.md'
    if client_doc.is_file():
        shutil.copy2(client_doc, doc_root / 'client.md')
    platforms_doc = REPO_ROOT / 'docs' / 'platforms.md'
    if platforms_doc.is_file() and not (doc_root / 'platforms.md').is_file():
        shutil.copy2(platforms_doc, doc_root / 'platforms.md')
    client_lic_src = REPO_ROOT / 'licenses' / 'client'
    if client_lic_src.is_dir():
        client_lic_dst = doc_root / 'licenses' / 'client'
        client_lic_dst.mkdir(parents=True, exist_ok=True)
        for item in client_lic_src.iterdir():
            if item.is_file():
                shutil.copy2(item, client_lic_dst / item.name)


def write_camoufox_source_notice(doc_root: Path, manifest: dict, platform: str) -> None:
    pin = manifest['camoufox']
    ver = pin['version']
    sha256 = pin['artifacts'][platform]['sha256']
    firefox_ver = ver.split('-', 1)[0]
    notice_dir = doc_root / 'licenses' / 'camoufox'
    notice_dir.mkdir(parents=True, exist_ok=True)
    lines = [
        'Camoufox Bundled Runtime — Source Code & License Notice',
        '',
        'Component: Camoufox',
        f'Bundled Version: {ver}',
        f'Target Platform: {platform}',
        f'Archive SHA-256: {sha256}',
        'License: Mozilla Public License, Version 2.0 (MPL-2.0)',
        'License Text: https://mozilla.org/MPL/2.0/ (also installed at share/doc/ais2api/LICENSE)',
        '',
        'Corresponding Source Code:',
        f'- Official Camoufox repository (pinned tag v{ver}):',
        f'  https://github.com/daijro/camoufox (tag v{ver})',
        f'  https://github.com/daijro/camoufox/releases/tag/v{ver}',
        f'- Upstream Mozilla Firefox {firefox_ver} source archive:',
        f'  https://archive.mozilla.org/pub/firefox/releases/{firefox_ver}/source/',
        '',
        'This package distributes the unmodified official Camoufox binary release',
        'matching runtime-manifest.json. For full source code offers covering ais2api,',
        'SpiderMonkey, and Camoufox, see share/doc/ais2api/SOURCE_OFFER.md.',
        '',
    ]
    (notice_dir / 'SOURCE_AND_LICENSE.txt').write_bytes('\n'.join(lines).encode('utf-8'))


def ensure_camoufox_bundled(stage_dir: Path, core_exe: Path, platform: str, manifest: dict,
                            camoufox_dir: Path | None) -> None:
    ver = manifest['camoufox']['version']
    target_dir = stage_dir / 'bin' / 'camoufox-runtime' / f'{ver}-{platform}'
    marker = target_dir / '.ais2api-runtime.json'
    if not marker.is_file():
        if camoufox_dir is not None:
            if not (camoufox_dir / '.ais2api-runtime.json').is_file():
                raise RuntimeError(f'--camoufox-dir missing .ais2api-runtime.json: {camoufox_dir}')
            if target_dir.exists():
                shutil.rmtree(target_dir)
            shutil.copytree(camoufox_dir, target_dir)
        else:
            with tempfile.TemporaryDirectory(prefix='ais2api-camoufox-setup-') as td:
                tmp_root = Path(td)
                cfg = tmp_root / 'config.json'
                data_dir = tmp_root / 'data'
                env = os.environ.copy()
                env['AIS2API_DATA_DIR'] = str(data_dir)
                run_cmd(
                    [str(core_exe), 'setup', '--config', str(cfg), '--yes', '--backend', 'camoufox'],
                    cwd=tmp_root,
                    env=env,
                    label=f'{core_exe.name} setup --yes --backend camoufox',
                )
                candidates = list(data_dir.rglob('.ais2api-runtime.json'))
                if not candidates:
                    raise RuntimeError('Camoufox setup completed but .ais2api-runtime.json was not found')
                found_dir = candidates[0].parent
                if target_dir.exists():
                    shutil.rmtree(target_dir)
                shutil.copytree(found_dir, target_dir)
    if platform.startswith('linux-'):
        camo_bin = target_dir / 'camoufox-bin'
        if camo_bin.is_file():
            camo_bin.chmod(camo_bin.stat().st_mode | 0o755)
    write_camoufox_source_notice(stage_dir / 'share' / 'doc' / 'ais2api', manifest, platform)


def publish_desktop_client(platform: str) -> Path:
    rid = PLATFORM_RIDS[platform]
    dotnet_exe = find_dotnet()
    csproj = REPO_ROOT / 'client' / 'src' / 'Ais2Api.Client.Desktop' / 'Ais2Api.Client.Desktop.csproj'
    run_cmd(
        [
            dotnet_exe, 'publish', str(csproj),
            '-c', 'Release',
            '-r', rid,
            '--self-contained', 'true',
        ],
        cwd=REPO_ROOT,
        env=dotnet_env(dotnet_exe),
    )
    publish_dir = REPO_ROOT / 'build' / 'client' / 'publish' / 'Ais2Api.Client.Desktop' / f'release_{rid}'
    if not publish_dir.is_dir():
        raise RuntimeError(f'Expected NativeAOT publish directory not found: {publish_dir}')
    return publish_dir


def resolve_core_install_dir(platform: str, explicit: Path | None) -> Path:
    if explicit is not None:
        if not explicit.is_dir():
            raise RuntimeError(f'--core-install-dir does not exist: {explicit}')
        return explicit
    defaults = [
        REPO_ROOT / 'build' / 'windows-sm' / 'install',
        REPO_ROOT / 'build' / 'windows' / 'install',
    ] if platform == 'windows-x64' else [
        REPO_ROOT / 'build' / 'linux' / 'install',
        REPO_ROOT / 'build' / platform / 'install',
    ]
    for cand in defaults:
        if cand.is_dir():
            return cand
    raise RuntimeError(f'Could not locate C++ core install directory for {platform}; pass --core-install-dir')


def stage_desktop_payload(platform: str, client_publish_dir: Path, core_install_dir: Path,
                          stage_dir: Path, *, without_camoufox: bool,
                          camoufox_dir: Path | None) -> None:
    if stage_dir.exists():
        shutil.rmtree(stage_dir)
    stage_dir.mkdir(parents=True, exist_ok=True)

    # 1. Copy client NativeAOT binaries and Avalonia runtime libs
    copy_tree_filtered(client_publish_dir, stage_dir)

    # 2. Copy C++ core bin/ and share/ (excluding standalone CLI launchers)
    for subdir in ('bin', 'share'):
        src_sub = core_install_dir / subdir
        if src_sub.is_dir():
            copy_tree_filtered(src_sub, stage_dir / subdir, exclude_names={'start.cmd', 'start.sh'})

    # 3. Ensure MPL-2.0 source offers & client dependency licenses
    ensure_client_notices(stage_dir / 'share' / 'doc' / 'ais2api')

    # 4. Ensure executable bits and strip debug sections on Linux
    if platform.startswith('linux-'):
        for rel in ('ais2api-client', 'bin/ais2api'):
            exe = stage_dir / rel
            if exe.is_file():
                exe.chmod(exe.stat().st_mode | 0o755)
        strip_tool = shutil.which('llvm-strip') or shutil.which('strip')
        core_bin = stage_dir / 'bin' / 'ais2api'
        if strip_tool and core_bin.is_file():
            run_cmd([strip_tool, '--strip-debug', str(core_bin)])

    # 5. Bundle pinned Camoufox unless --without-camoufox (dev only)
    if without_camoufox:
        camo_root = stage_dir / 'bin' / 'camoufox-runtime'
        if camo_root.exists():
            shutil.rmtree(camo_root)
    else:
        core_exe = stage_dir / 'bin' / ('ais2api.exe' if platform == 'windows-x64' else 'ais2api')
        if not core_exe.is_file():
            raise RuntimeError(f'Core gateway executable missing from stage: {core_exe}')
        ensure_camoufox_bundled(stage_dir, core_exe, platform, read_manifest(), camoufox_dir)


def _link_or_copy(src: str | os.PathLike[str], dst: str | os.PathLike[str]) -> str | os.PathLike[str]:
    """Hardlink regular files on the same filesystem, falling back to shutil.copy2 on OSError."""
    try:
        os.link(src, dst)
        return dst
    except OSError:
        return shutil.copy2(src, dst)


def build_windows(version: str, formats: list[str], client_publish_dir: Path,
                  core_install_dir: Path, stage_root: Path, output_dir: Path, *,
                  without_camoufox: bool, camoufox_dir: Path | None) -> list[Path]:
    base_stage = stage_root / 'windows-x64-payload'
    stage_desktop_payload(
        'windows-x64', client_publish_dir, core_install_dir, base_stage,
        without_camoufox=without_camoufox, camoufox_dir=camoufox_dir,
    )
    output_dir.mkdir(parents=True, exist_ok=True)
    portable_flag = base_stage / 'portable.flag'
    if portable_flag.exists():
        portable_flag.unlink()

    def _build_7z() -> Path:
        seven_zip = find_7z()
        root_name = f'ais2api-client-{version}-Windows-AMD64'
        pkg_wrap = stage_root / 'windows-x64-7z'
        if pkg_wrap.exists():
            shutil.rmtree(pkg_wrap)
        pkg_dir = pkg_wrap / root_name
        shutil.copytree(base_stage, pkg_dir, copy_function=_link_or_copy)
        (pkg_dir / 'portable.flag').write_bytes(
            b'# Portable mode enabled for archive distribution.\n'
        )
        out_7z = output_dir / f'{root_name}.7z'
        if out_7z.exists():
            out_7z.unlink()
        run_cmd([seven_zip, 'a', '-t7z', '-mx=7', '-mmt=on', str(out_7z), root_name], cwd=pkg_wrap)
        write_sha256(out_7z)
        return out_7z

    def _build_msi() -> Path:
        wix_exe = find_wix()
        out_msi = output_dir / f'ais2api-client-{version}-Windows-AMD64.msi'
        if out_msi.exists():
            out_msi.unlink()
        run_cmd([
            wix_exe, 'build',
            str(INSTALLER_DIR / 'windows' / 'Package.wxs'),
            '-arch', 'x64',
            '-pdbtype', 'none',
            '-d', f'ProductVersion={version}',
            '-d', f'StageDir={base_stage.resolve()}',
            '-d', f'IconPath={(ASSETS_DIR / "ais2api.ico").resolve()}',
            '-o', str(out_msi.resolve()),
        ])
        write_sha256(out_msi)
        return out_msi

    builders: list[tuple[str, object]] = []
    if '7z' in formats:
        builders.append(('7z', _build_7z))
    if 'msi' in formats:
        builders.append(('msi', _build_msi))

    artifacts: list[Path] = []
    if len(builders) > 1:
        with concurrent.futures.ThreadPoolExecutor(max_workers=len(builders)) as pool:
            futures = [pool.submit(fn) for _, fn in builders]
            for fut in futures:
                artifacts.append(fut.result())
    else:
        for _, fn in builders:
            artifacts.append(fn())

    return artifacts


def stage_linux_icons(icon_base: Path) -> None:
    for size in ICON_SIZES:
        src = ASSETS_DIR / f'ais2api-{size}.png'
        if src.is_file():
            dst = icon_base / f'{size}x{size}' / 'apps' / 'ais2api-client.png'
            dst.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(src, dst)


def normalize_tar_info(tarinfo: tarfile.TarInfo) -> tarfile.TarInfo:
    tarinfo.uid = 0
    tarinfo.gid = 0
    tarinfo.uname = 'root'
    tarinfo.gname = 'root'
    return tarinfo


def build_linux(platform: str, version: str, formats: list[str], client_publish_dir: Path,
                core_install_dir: Path, stage_root: Path, output_dir: Path, *,
                without_camoufox: bool, camoufox_dir: Path | None) -> list[Path]:
    arch_label = 'X64' if platform == 'linux-x64' else 'ARM64'
    deb_arch = 'amd64' if platform == 'linux-x64' else 'arm64'
    appimage_arch = 'x86_64' if platform == 'linux-x64' else 'aarch64'

    base_stage = stage_root / f'{platform}-payload'
    stage_desktop_payload(
        platform, client_publish_dir, core_install_dir, base_stage,
        without_camoufox=without_camoufox, camoufox_dir=camoufox_dir,
    )
    stage_linux_icons(base_stage / 'share' / 'icons' / 'hicolor')
    launcher_dst = base_stage / 'ais2api-client-launch.sh'
    shutil.copy2(INSTALLER_DIR / 'linux' / 'ais2api-client-launch.sh', launcher_dst)
    launcher_dst.chmod(0o755)

    output_dir.mkdir(parents=True, exist_ok=True)
    prefix = f'ais2api-client-{version}-Linux-{arch_label}'

    def _build_targz() -> Path:
        tar_wrap = stage_root / f'{platform}-targz'
        if tar_wrap.exists():
            shutil.rmtree(tar_wrap)
        pkg_dir = tar_wrap / prefix
        shutil.copytree(base_stage, pkg_dir, symlinks=True, copy_function=_link_or_copy)
        install_sh = pkg_dir / 'install-desktop.sh'
        shutil.copy2(INSTALLER_DIR / 'linux' / 'install-desktop.sh', install_sh)
        install_sh.chmod(0o755)
        (pkg_dir / 'portable.flag.example').write_bytes(
            b'# Rename this file to portable.flag to store config.json and data/ next to ais2api-client.\n'
        )
        out_tgz = output_dir / f'{prefix}.tar.gz'
        tar_exe = shutil.which('tar')
        pigz_exe = shutil.which('pigz')
        if tar_exe and pigz_exe:
            run_cmd([
                tar_exe, '--owner=0', '--group=0', '--numeric-owner',
                '-I', 'pigz -6', '-cf', str(out_tgz), '-C', str(tar_wrap), prefix,
            ])
        else:
            with tarfile.open(out_tgz, 'w:gz', compresslevel=6) as tar:
                tar.add(pkg_dir, arcname=prefix, filter=normalize_tar_info)
        write_sha256(out_tgz)
        shutil.rmtree(tar_wrap)
        return out_tgz

    def _build_deb() -> Path:
        dpkg_deb = shutil.which('dpkg-deb')
        if not dpkg_deb:
            raise RuntimeError('dpkg-deb not found in PATH')
        deb_stage = stage_root / f'{platform}-deb'
        if deb_stage.exists():
            shutil.rmtree(deb_stage)
        opt_dir = deb_stage / 'opt' / 'ais2api-client'
        shutil.copytree(base_stage, opt_dir, symlinks=True, copy_function=_link_or_copy)
        usr_bin = deb_stage / 'usr' / 'bin'
        usr_bin.mkdir(parents=True, exist_ok=True)
        os.symlink('/opt/ais2api-client/ais2api-client-launch.sh', usr_bin / 'ais2api-client')
        apps_dir = deb_stage / 'usr' / 'share' / 'applications'
        apps_dir.mkdir(parents=True, exist_ok=True)
        shutil.copy2(INSTALLER_DIR / 'linux' / 'ais2api-client.desktop', apps_dir / 'ais2api-client.desktop')
        stage_linux_icons(deb_stage / 'usr' / 'share' / 'icons' / 'hicolor')

        total_bytes = sum(p.stat().st_size for p in deb_stage.rglob('*') if p.is_file() and not p.is_symlink())
        installed_kib = max(1, (total_bytes + 1023) // 1024)
        control_tpl = (INSTALLER_DIR / 'linux' / 'control.in').read_text(encoding='utf-8')
        control_text = (
            control_tpl
            .replace('@VERSION@', version)
            .replace('@DEB_ARCH@', deb_arch)
            .replace('@INSTALLED_SIZE@', str(installed_kib))
        )
        debian_dir = deb_stage / 'DEBIAN'
        debian_dir.mkdir(parents=True, exist_ok=True)
        (debian_dir / 'control').write_bytes(control_text.encode('utf-8'))

        out_deb = output_dir / f'{prefix}.deb'
        run_cmd([dpkg_deb, '--root-owner-group', '-Zxz', '-z3', '--build', str(deb_stage), str(out_deb)])
        write_sha256(out_deb)
        shutil.rmtree(deb_stage)
        return out_deb

    def _build_appimage() -> Path:
        appimagetool = os.environ.get('APPIMAGETOOL') or shutil.which('appimagetool')
        if not appimagetool:
            raise RuntimeError('appimagetool not found in PATH or APPIMAGETOOL env var')
        appdir = stage_root / f'{platform}-AppDir'
        if appdir.exists():
            shutil.rmtree(appdir)
        lib_dir = appdir / 'usr' / 'lib' / 'ais2api-client'
        shutil.copytree(base_stage, lib_dir, symlinks=True, copy_function=_link_or_copy)
        apprun_dst = appdir / 'AppRun'
        shutil.copy2(INSTALLER_DIR / 'linux' / 'AppRun', apprun_dst)
        apprun_dst.chmod(0o755)
        shutil.copy2(INSTALLER_DIR / 'linux' / 'ais2api-client.desktop', appdir / 'ais2api-client.desktop')
        shutil.copy2(ASSETS_DIR / 'ais2api-256.png', appdir / 'ais2api-client.png')
        shutil.copy2(ASSETS_DIR / 'ais2api-256.png', appdir / '.DirIcon')
        stage_linux_icons(appdir / 'usr' / 'share' / 'icons' / 'hicolor')

        out_appimage = output_dir / f'{prefix}.AppImage'
        env = os.environ.copy()
        env['ARCH'] = appimage_arch
        env['APPIMAGE_EXTRACT_AND_RUN'] = '1'
        run_cmd([appimagetool, '--no-appstream', str(appdir), str(out_appimage)], env=env)
        out_appimage.chmod(out_appimage.stat().st_mode | 0o755)
        write_sha256(out_appimage)
        shutil.rmtree(appdir)
        return out_appimage

    builders: list[tuple[str, object]] = []
    if 'targz' in formats:
        builders.append(('targz', _build_targz))
    if 'deb' in formats:
        builders.append(('deb', _build_deb))
    if 'appimage' in formats:
        builders.append(('appimage', _build_appimage))

    artifacts: list[Path] = []
    if len(builders) > 1:
        with concurrent.futures.ThreadPoolExecutor(max_workers=len(builders)) as pool:
            futures = [pool.submit(fn) for _, fn in builders]
            for fut in futures:
                artifacts.append(fut.result())
    else:
        for _, fn in builders:
            artifacts.append(fn())

    return artifacts


def generate_macos_icns(resources_dir: Path, work_dir: Path) -> None:
    iconutil = shutil.which('iconutil')
    if not iconutil:
        shutil.copy2(ASSETS_DIR / 'ais2api-256.png', resources_dir / 'ais2api.png')
        return
    iconset = work_dir / 'ais2api.iconset'
    if iconset.exists():
        shutil.rmtree(iconset)
    iconset.mkdir(parents=True, exist_ok=True)
    hi_dpi = '@' + '2x.png'
    mapping = {
        'icon_16x16.png': 'ais2api-16.png',
        f'icon_16x16{hi_dpi}': 'ais2api-32.png',
        'icon_32x32.png': 'ais2api-32.png',
        f'icon_32x32{hi_dpi}': 'ais2api-64.png',
        'icon_128x128.png': 'ais2api-128.png',
        f'icon_128x128{hi_dpi}': 'ais2api-256.png',
        'icon_256x256.png': 'ais2api-256.png',
    }
    for dst_name, src_name in mapping.items():
        src = ASSETS_DIR / src_name
        if src.is_file():
            shutil.copy2(src, iconset / dst_name)
    run_cmd([iconutil, '-c', 'icns', str(iconset), '-o', str(resources_dir / 'ais2api.icns')])


def build_macos(version: str, client_publish_dir: Path, stage_root: Path, output_dir: Path) -> list[Path]:
    dmg_stage = stage_root / 'macos-arm64-dmg'
    if dmg_stage.exists():
        shutil.rmtree(dmg_stage)
    app_bundle = dmg_stage / 'ais2api-client.app'
    contents = app_bundle / 'Contents'
    macos_dir = contents / 'MacOS'
    resources_dir = contents / 'Resources'
    macos_dir.mkdir(parents=True, exist_ok=True)
    resources_dir.mkdir(parents=True, exist_ok=True)

    # Copy pure remote client payload (explicitly excluding any C++ server binary)
    copy_tree_filtered(client_publish_dir, macos_dir, exclude_names={'ais2api', 'ais2api.exe', 'camoufox-runtime'})
    main_bin = macos_dir / 'ais2api-client'
    if not main_bin.is_file():
        raise RuntimeError(f'macOS client binary not found: {main_bin}')
    main_bin.chmod(0o755)

    plist_tpl = (INSTALLER_DIR / 'macos' / 'Info.plist.in').read_text(encoding='utf-8')
    (contents / 'Info.plist').write_bytes(plist_tpl.replace('@VERSION@', version).encode('utf-8'))
    generate_macos_icns(resources_dir, stage_root)
    ensure_client_notices(resources_dir / 'share' / 'doc' / 'ais2api')

    codesign = shutil.which('codesign')
    if not codesign:
        raise RuntimeError('codesign not found (macOS host required)')
    run_cmd([codesign, '--force', '--deep', '--sign', '-', str(app_bundle)])
    run_cmd([codesign, '--verify', '--deep', '--strict', str(app_bundle)])

    os.symlink('/Applications', dmg_stage / 'Applications')
    shutil.copy2(INSTALLER_DIR / 'macos' / 'README-macOS.txt', dmg_stage / 'README-macOS.txt')

    hdiutil = shutil.which('hdiutil')
    if not hdiutil:
        raise RuntimeError('hdiutil not found (macOS host required)')
    output_dir.mkdir(parents=True, exist_ok=True)
    out_dmg = output_dir / f'ais2api-client-{version}-macOS-ARM64.dmg'
    if out_dmg.exists():
        out_dmg.unlink()
    run_cmd([
        hdiutil, 'create',
        '-volname', f'ais2api Client {version}',
        '-srcfolder', str(dmg_stage),
        '-ov',
        '-format', 'UDZO',
        str(out_dmg),
    ])
    write_sha256(out_dmg)
    return [out_dmg]


def build_android_native_so(sdk_root: Path) -> Path:
    ndk_root = find_android_ndk(sdk_root)
    vcpkg_root = Path(os.environ.get('VCPKG_ROOT') or (REPO_ROOT / '.tools' / 'vcpkg'))
    if not (vcpkg_root / 'scripts' / 'buildsystems' / 'vcpkg.cmake').is_file():
        raise RuntimeError(f'vcpkg toolchain not found under {vcpkg_root}')
    build_dir = REPO_ROOT / 'build' / 'android-arm64'
    cmake = shutil.which('cmake')
    if not cmake:
        raise RuntimeError('cmake not found in PATH')
    fpgen_dir = ensure_fpgen_model_dir()
    configure_cmd = [
        cmake, '-S', str(REPO_ROOT), '-B', str(build_dir), '-G', 'Ninja',
        '-DCMAKE_BUILD_TYPE=Release',
        f'-DCMAKE_TOOLCHAIN_FILE={vcpkg_root / "scripts" / "buildsystems" / "vcpkg.cmake"}',
        f'-DVCPKG_CHAINLOAD_TOOLCHAIN_FILE={ndk_root / "build" / "cmake" / "android.toolchain.cmake"}',
        f'-DVCPKG_OVERLAY_TRIPLETS={REPO_ROOT / "scripts" / "triplets"}',
        '-DVCPKG_TARGET_TRIPLET=arm64-android-static-release',
        '-DANDROID_ABI=arm64-v8a',
        '-DANDROID_PLATFORM=android-28',
        '-DANDROID_STL=c++_static',
        '-DBUILD_TESTING=OFF',
        '-DAIS2API_BUILD_WEBUI=ON',
        '-DAIS2API_EMBED_FPGEN=ON',
        f'-DAIS2API_FPGEN_MODEL_DIR={fpgen_dir}',
    ]
    env = os.environ.copy()
    env['ANDROID_NDK_HOME'] = str(ndk_root)
    env['ANDROID_NDK_ROOT'] = str(ndk_root)
    run_cmd(configure_cmd, env=env)
    run_cmd([cmake, '--build', str(build_dir), '--target', 'ais2api', '--parallel'], env=env)

    raw_exe = build_dir / 'ais2api'
    if not raw_exe.is_file():
        raise RuntimeError(f'Built Android native gateway not found: {raw_exe}')
    out_so = build_dir / 'libais2api_exec.so'
    shutil.copy2(raw_exe, out_so)

    strip_candidates = list((ndk_root / 'toolchains' / 'llvm' / 'prebuilt').glob('*/bin/llvm-strip*'))
    if strip_candidates:
        run_cmd([str(strip_candidates[0]), '--strip-debug', str(out_so)])
    return out_so


def build_android(version: str, android_so: Path | None, stage_root: Path, output_dir: Path, *,
                  require_release_signing: bool = False) -> list[Path]:
    if require_release_signing and not (
        os.environ.get('ANDROID_KEYSTORE_BASE64', '').strip()
        or os.environ.get('ANDROID_KEYSTORE_PATH', '').strip()
    ):
        raise RuntimeError(
            '--require-release-signing requires ANDROID_KEYSTORE_BASE64 or ANDROID_KEYSTORE_PATH'
        )
    sdk_root = find_android_sdk()
    java_home = find_java_home()
    if java_home is None:
        raise RuntimeError('JDK 17/21 not found (set JAVA_HOME or run .tools/helpers/setup-android-sdk.ps1)')
    so_path = android_so.resolve() if android_so is not None else build_android_native_so(sdk_root).resolve()
    if not so_path.is_file():
        raise RuntimeError(f'Android native gateway .so not found: {so_path}')

    dotnet_exe = find_dotnet(prefer_android=True)
    extra_env = {
        'JAVA_HOME': str(java_home),
        'ANDROID_HOME': str(sdk_root),
        'ANDROID_SDK_ROOT': str(sdk_root),
    }
    ndk_root: Path | None = None
    try:
        ndk_root = find_android_ndk(sdk_root)
        extra_env['ANDROID_NDK_HOME'] = str(ndk_root)
        extra_env['ANDROID_NDK_ROOT'] = str(ndk_root)
    except RuntimeError:
        pass
    env = dotnet_env(dotnet_exe, extra_env, prepend_paths=[str(java_home / 'bin')])

    android_csproj = REPO_ROOT / 'client' / 'src' / 'Ais2Api.Client.Android' / 'Ais2Api.Client.Android.csproj'
    android_stage = stage_root / 'android-arm64'
    if android_stage.exists():
        shutil.rmtree(android_stage)
    publish_out = android_stage / 'publish'
    publish_out.mkdir(parents=True, exist_ok=True)

    publish_cmd = [
        dotnet_exe, 'publish', str(android_csproj),
        '-c', 'Release',
        '-f', 'net10.0-android',
        '-r', 'android-arm64',
        f'-p:Ais2ApiAndroidNativeExecPath={so_path}',
        '-p:RequireNativeGateway=true',
        f'-p:ApplicationDisplayVersion={version}',
        f'-p:AndroidSdkDirectory={sdk_root}',
        f'-p:JavaSdkDirectory={java_home}',
        '-p:AndroidKeyStore=false',
        '-o', str(publish_out),
    ]
    if ndk_root is not None:
        publish_cmd.append(f'-p:AndroidNdkDirectory={ndk_root}')
    run_cmd(publish_cmd, cwd=REPO_ROOT, env=env)

    apks = sorted(publish_out.glob('*.apk'))
    if not apks:
        fallback_dir = REPO_ROOT / 'build' / 'client' / 'publish' / 'Ais2Api.Client.Android'
        apks = sorted(fallback_dir.rglob('*.apk')) if fallback_dir.is_dir() else []
    if not apks:
        raise RuntimeError(f'No .apk produced by dotnet publish in {publish_out}')
    unsigned_candidates = [p for p in apks if not p.name.endswith('-Signed.apk')]
    raw_apk = unsigned_candidates[0] if unsigned_candidates else apks[0]

    zipalign = find_android_build_tool(sdk_root, 'zipalign')
    apksigner = find_android_build_tool(sdk_root, 'apksigner')

    aligned_apk = android_stage / 'aligned.apk'
    run_cmd([str(zipalign), '-P', '16', '-f', '4', str(raw_apk), str(aligned_apk)], env=env)

    output_dir.mkdir(parents=True, exist_ok=True)
    out_apk = output_dir / f'ais2api-client-{version}-Android-ARM64.apk'
    if out_apk.exists():
        out_apk.unlink()

    with tempfile.TemporaryDirectory(prefix='ais2api-apk-sign-') as ks_td:
        ks_dir = Path(ks_td)
        ks_b64 = os.environ.get('ANDROID_KEYSTORE_BASE64', '').strip()
        ks_path_env = os.environ.get('ANDROID_KEYSTORE_PATH', '').strip()
        if ks_b64 or ks_path_env:
            if ks_b64:
                ks_file = ks_dir / 'release.keystore'
                ks_file.write_bytes(base64.b64decode(ks_b64))
            else:
                ks_file = Path(ks_path_env)
            ks_pass = os.environ.get('ANDROID_KEYSTORE_PASSWORD', '')
            key_alias = os.environ.get('ANDROID_KEY_ALIAS', '')
            key_pass = os.environ.get('ANDROID_KEY_PASSWORD') or ks_pass
            if not ks_pass or not key_alias:
                raise RuntimeError('ANDROID_KEYSTORE_PASSWORD and ANDROID_KEY_ALIAS must be set with keystore')
        else:
            if require_release_signing:
                raise RuntimeError(
                    '--require-release-signing requires ANDROID_KEYSTORE_BASE64 or ANDROID_KEYSTORE_PATH'
                )
            ks_file = ks_dir / 'ephemeral-ci.keystore'
            ks_pass = secrets.token_hex(16)
            key_pass = ks_pass
            key_alias = 'ais2api-build'
            keytool = java_home / 'bin' / ('keytool.exe' if is_windows_host() else 'keytool')
            run_cmd(
                [
                    str(keytool), '-genkeypair', '-noprompt',
                    '-keystore', str(ks_file),
                    '-storepass', ks_pass,
                    '-keypass', key_pass,
                    '-alias', key_alias,
                    '-keyalg', 'RSA',
                    '-keysize', '2048',
                    '-validity', '3650',
                    '-dname', 'CN=ais2api Build, O=ais2api, C=US',
                ],
                env=env,
                label='keytool -genkeypair (ephemeral build keystore)',
            )

        sign_env = env.copy()
        sign_env['AIS2API_KS_PASS'] = ks_pass
        sign_env['AIS2API_KEY_PASS'] = key_pass
        run_cmd(
            [
                str(apksigner), 'sign',
                '--ks', str(ks_file),
                '--ks-pass', 'env:AIS2API_KS_PASS',
                '--ks-key-alias', key_alias,
                '--key-pass', 'env:AIS2API_KEY_PASS',
                '--v2-signing-enabled', 'true',
                '--v3-signing-enabled', 'true',
                '--out', str(out_apk),
                str(aligned_apk),
            ],
            env=sign_env,
            label=f'apksigner sign --v2 --v3 -> {out_apk.name}',
        )

    run_cmd(
        [str(apksigner), 'verify', '--min-sdk-version', '28', str(out_apk)],
        env=env,
        label=f'apksigner verify --min-sdk-version 28 {out_apk.name}',
    )
    write_sha256(out_apk)
    return [out_apk]


def parse_formats(platform: str, raw: str | None) -> list[str]:
    allowed = PLATFORM_FORMATS[platform]
    if not raw:
        return list(allowed)
    chosen = [part.strip().lower() for part in raw.split(',') if part.strip()]
    invalid = [fmt for fmt in chosen if fmt not in allowed]
    if invalid:
        raise ValueError(f'Unsupported format(s) for {platform}: {invalid}; allowed: {list(allowed)}')
    return chosen


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        '--platform',
        choices=list(PLATFORM_FORMATS.keys()),
        default=None,
        help='Target platform (defaults to host platform)',
    )
    parser.add_argument(
        '--formats',
        default=None,
        help='Comma-separated formats (e.g. 7z,msi or targz,deb,appimage)',
    )
    parser.add_argument('--core-install-dir', type=Path, default=None, help='Pre-built C++ core install directory')
    parser.add_argument('--client-publish-dir', type=Path, default=None, help='Pre-published Avalonia NativeAOT directory')
    parser.add_argument('--android-so', type=Path, default=None, help='Pre-built Android ARM64 libais2api_exec.so')
    parser.add_argument('--camoufox-dir', type=Path, default=None, help='Pre-fetched Camoufox runtime directory')
    parser.add_argument('--output-dir', type=Path, default=REPO_ROOT / 'build' / 'client-pkg' / 'packages')
    parser.add_argument('--stage-root', type=Path, default=REPO_ROOT / 'build' / 'client-pkg' / 'stage')
    parser.add_argument('--version', default=None, help='Override package version (default: CMakeLists.txt)')
    parser.add_argument(
        '--without-camoufox',
        action='store_true',
        help='Dev-only flag: omit bundled Camoufox runtime on desktop platforms',
    )
    parser.add_argument(
        '--require-release-signing',
        action='store_true',
        help='Fail Android packaging unless ANDROID_KEYSTORE_BASE64 or ANDROID_KEYSTORE_PATH is set',
    )
    parser.add_argument(
        '--ensure-fpgen-model',
        action='store_true',
        help='Resolve/download and verify the pinned fpgen model directory, print its path, and exit',
    )
    args = parser.parse_args(argv)

    if args.ensure_fpgen_model:
        print(ensure_fpgen_model_dir())
        return 0

    target_platform = args.platform or detect_host_platform()
    formats = parse_formats(target_platform, args.formats)
    version = args.version or read_canonical_version()

    if target_platform == 'android-arm64':
        artifacts = build_android(
            version, args.android_so, args.stage_root, args.output_dir,
            require_release_signing=args.require_release_signing,
        )
    elif target_platform == 'macos-arm64':
        publish_dir = args.client_publish_dir or publish_desktop_client(target_platform)
        artifacts = build_macos(version, publish_dir, args.stage_root, args.output_dir)
    elif target_platform == 'windows-x64':
        publish_dir = args.client_publish_dir or publish_desktop_client(target_platform)
        core_dir = resolve_core_install_dir(target_platform, args.core_install_dir)
        artifacts = build_windows(
            version, formats, publish_dir, core_dir, args.stage_root, args.output_dir,
            without_camoufox=args.without_camoufox, camoufox_dir=args.camoufox_dir,
        )
    else:
        publish_dir = args.client_publish_dir or publish_desktop_client(target_platform)
        core_dir = resolve_core_install_dir(target_platform, args.core_install_dir)
        artifacts = build_linux(
            target_platform, version, formats, publish_dir, core_dir, args.stage_root, args.output_dir,
            without_camoufox=args.without_camoufox, camoufox_dir=args.camoufox_dir,
        )

    print('\nBuilt artifacts:')
    for art in artifacts:
        print(f'  {art} ({art.stat().st_size} bytes) + {art.name}.sha256')
    return 0


if __name__ == '__main__':
    try:
        sys.exit(main())
    except Exception as exc:
        print(f'build-client failed: {type(exc).__name__}: {exc}', file=sys.stderr)
        sys.exit(1)
