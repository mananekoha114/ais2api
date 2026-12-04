#!/usr/bin/env python3
# Copyright (c) 2026 Mana Nekoha (mananekoha114)
# SPDX-License-Identifier: MPL-2.0
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.
"""Validate all ais2api-client release packages across 4 platforms and 7 formats."""
from __future__ import annotations

import argparse
import hashlib
import importlib.util
import io
import json
import os
from pathlib import Path, PurePosixPath
import plistlib
import re
import shutil
import stat
import struct
import subprocess
import sys
import tarfile
import tempfile
import zipfile

SCRIPTS_DIR = Path(__file__).resolve().parent
_pkg_spec = importlib.util.spec_from_file_location('check_package', SCRIPTS_DIR / 'check-package.py')
_pkg_mod = importlib.util.module_from_spec(_pkg_spec)
_pkg_spec.loader.exec_module(_pkg_mod)

ANDROID_LIBRARIES = _pkg_mod.ANDROID_LIBRARIES
BUILD_TAG = _pkg_mod.BUILD_TAG
check_build_mode = _pkg_mod.check_build_mode
check_camoufox = _pkg_mod.check_camoufox
elf_runtime = _pkg_mod.elf_runtime
sha256_digest = _pkg_mod.sha256_digest

CFB_MAGIC = b'\xd0\xcf\x11\xe0\xa1\xb1\x1a\xe1'
APK_SIG_BLOCK_MAGIC = b'APK Sig Block 42'
APK_V2_SCHEME_ID = 0x7109871A
APK_V3_SCHEME_ID = 0xF05368C0
SQUASHFS_MAGIC = b'hsqs'
DMG_KOLY_MAGIC = b'koly'

EM_X86_64 = 62
EM_AARCH64 = 183
PE_MACHINE_AMD64 = 0x8664
PE32_PLUS_MAGIC = 0x020B
MACHO_MAGIC_64 = 0xFEEDFACF
MACHO_FAT_MAGIC = 0xCAFEBABE
MACHO_FAT_CIGAM = 0xBEBAFECA
MACHO_CPU_TYPE_ARM64 = 0x0100000C

FORBIDDEN_PARTS = frozenset({
    '.tools', '.analysis', '.git', 'vcpkg_installed', 'data', 'dumps',
    'server-logs', '.env', 'installation.json', 'config.yaml', 'config.json',
    'config.local.json', 'credentials', 'secrets', 'cookies.json',
    'cookies.txt', 'storage_state.json', 'storage-state.json', 'service.log',
    'state.sqlite3', 'usage.sqlite3',
})

FORBIDDEN_EXTENSIONS = re.compile(r'\.(?:pdb|wixpdb|lib|a|exp|ilk)$', re.IGNORECASE)
BIN_FORBIDDEN_LIB = re.compile(r'\.(?:dll|dylib|a|lib|pdb|exp|ilk)$|\.so(?:\.[0-9]+)*$', re.IGNORECASE)

REQUIRED_CLIENT_LICENSES = frozenset({
    'ANGLE-LICENSE.txt',
    'Avalonia-LICENSE.txt',
    'CommunityToolkit-Mvvm-LICENSE.txt',
    'dotnet-runtime-LICENSE.txt',
    'Fluent-System-Icons-LICENSE.txt',
    'HarfBuzzSharp-LICENSE.txt',
    'SkiaSharp-LICENSE.txt',
    'Tmds-DBus-Protocol-LICENSE.txt',
})

# The APK ships the shared UI stack plus AndroidX / Kotlin libraries through the
# .NET for Android bindings (MIT bindings, Apache-2.0 Java libraries).
REQUIRED_ANDROID_LICENSES = frozenset({
    'Avalonia-LICENSE.txt',
    'CommunityToolkit-Mvvm-LICENSE.txt',
    'dotnet-runtime-LICENSE.txt',
    'Fluent-System-Icons-LICENSE.txt',
    'HarfBuzzSharp-LICENSE.txt',
    'SkiaSharp-LICENSE.txt',
    'android/dotnet-android-bindings-LICENSE.txt',
    'android/android-java-libraries-NOTICES.txt',
})

REQUIRED_DOC_FILES = frozenset({
    'LICENSE',
    'NOTICE',
    'SOURCE_OFFER.md',
    'THIRD_PARTY_NOTICES.md',
})

MSI_FORBIDDEN_MARKERS = (
    b'portable.flag',
    b'config.json',
    b'config.local.json',
    b'cookies.json',
    b'storage_state.json',
    b'state.sqlite3',
    b'usage.sqlite3',
    b'.wixpdb',
)


def verify_sha256_sidecar(path: Path) -> None:
    sidecar = Path(f'{path}.sha256')
    if not sidecar.is_file():
        raise ValueError('missing_sha256_sidecar')
    raw = sidecar.read_bytes()
    if b'\r' in raw or not raw.endswith(b'\n'):
        raise ValueError('sha256_sidecar_requires_lf')
    lines = raw.decode('utf-8').splitlines()
    if len(lines) != 1:
        raise ValueError('invalid_sha256_sidecar_format')
    match = re.fullmatch(r'([0-9a-f]{64})  (.+)', lines[0])
    if not match:
        raise ValueError('invalid_sha256_sidecar_format')
    expected_hex, expected_name = match.group(1), match.group(2)
    if expected_name != path.name:
        raise ValueError('sha256_sidecar_filename_mismatch')
    with path.open('rb') as handle:
        actual = sha256_digest(handle)
    if actual != expected_hex:
        raise ValueError('archive_checksum_mismatch')


def validate_safe_relpath(raw_name: str, *, allow_leading_dot_slash: bool = False) -> str:
    name = raw_name
    if allow_leading_dot_slash:
        while name.startswith('./'):
            name = name[2:]
    if not name or '\\' in name or ':' in name:
        raise ValueError('unsafe_archive_entry')
    pure = PurePosixPath(name)
    if pure.is_absolute() or '..' in pure.parts:
        raise ValueError('unsafe_archive_entry')
    if FORBIDDEN_PARTS.intersection(pure.parts):
        raise ValueError('private_or_build_files_in_archive')
    if FORBIDDEN_EXTENSIONS.search(pure.name):
        raise ValueError('forbidden_build_artifact_in_archive')
    return pure.as_posix()


def check_pe64_x86_64(data: bytes) -> None:
    if len(data) < 0x40 or data[:2] != b'MZ':
        raise ValueError('expected_PE_executable')
    pe_off = struct.unpack_from('<I', data, 0x3C)[0]
    if pe_off + 26 > len(data) or data[pe_off:pe_off + 4] != b'PE\x00\x00':
        raise ValueError('invalid_PE_header')
    machine = struct.unpack_from('<H', data, pe_off + 4)[0]
    if machine != PE_MACHINE_AMD64:
        raise ValueError('expected_PE_x86_64')
    opt_size = struct.unpack_from('<H', data, pe_off + 20)[0]
    if opt_size < 2 or pe_off + 24 + 2 > len(data):
        raise ValueError('invalid_PE_optional_header')
    opt_magic = struct.unpack_from('<H', data, pe_off + 24)[0]
    if opt_magic != PE32_PLUS_MAGIC:
        raise ValueError('expected_PE32_plus')


def parse_elf64(data: bytes, expected_machine: int) -> dict:
    if len(data) < 64 or data[:6] != b'\x7fELF\x02\x01':
        raise ValueError('expected_little_endian_ELF64')
    machine = struct.unpack_from('<H', data, 18)[0]
    if machine != expected_machine:
        raise ValueError('unexpected_ELF_architecture')
    phoff = struct.unpack_from('<Q', data, 32)[0]
    shoff = struct.unpack_from('<Q', data, 40)[0]
    phentsize, phnum, shentsize, shnum, shstrndx = struct.unpack_from('<HHHHH', data, 54)

    pt_load_aligns: list[int] = []
    if phnum > 0:
        if phentsize != 56 or phnum > 1024 or phoff + phentsize * phnum > len(data):
            raise ValueError('invalid_ELF_program_headers')
        for idx in range(phnum):
            p_type, _p_flags, p_offset, _p_vaddr, _p_paddr, p_filesz, _p_memsz, p_align = struct.unpack_from(
                '<IIQQQQQQ', data, phoff + idx * phentsize
            )
            if p_offset + p_filesz > len(data):
                raise ValueError('invalid_ELF_segment')
            if p_type == 1:
                pt_load_aligns.append(p_align)

    section_names: list[str] = []
    if shnum > 0:
        if shentsize < 64 or shnum > 65535 or shoff + shentsize * shnum > len(data):
            raise ValueError('invalid_ELF_section_headers')
        if shstrndx < shnum:
            str_hdr = shoff + shstrndx * shentsize
            str_off, str_size = struct.unpack_from('<QQ', data, str_hdr + 24)
            if str_off + str_size > len(data):
                raise ValueError('invalid_ELF_shstrtab')
            shstrtab = data[str_off:str_off + str_size]
            for idx in range(shnum):
                sh_name = struct.unpack_from('<I', data, shoff + idx * shentsize)[0]
                if sh_name < len(shstrtab):
                    end = shstrtab.find(b'\0', sh_name)
                    if end >= 0:
                        section_names.append(shstrtab[sh_name:end].decode('ascii', errors='replace'))

    return {
        'machine': machine,
        'pt_load_aligns': pt_load_aligns,
        'section_names': section_names,
    }


def check_elf_stripped(elf_info: dict) -> None:
    if '.debug_info' in elf_info['section_names']:
        raise ValueError('unstripped_elf_debug_info')


def check_macho_arm64(data: bytes) -> None:
    if len(data) < 16:
        raise ValueError('expected_MachO_ARM64')
    magic_le = struct.unpack_from('<I', data, 0)[0]
    if magic_le == MACHO_MAGIC_64:
        cputype = struct.unpack_from('<I', data, 4)[0]
        if cputype != MACHO_CPU_TYPE_ARM64:
            raise ValueError('expected_MachO_ARM64')
        return
    magic_be = struct.unpack_from('>I', data, 0)[0]
    if magic_be == MACHO_FAT_MAGIC:
        nfat = struct.unpack_from('>I', data, 4)[0]
        if nfat == 0 or 8 + nfat * 20 > len(data):
            raise ValueError('invalid_MachO_fat_header')
        for idx in range(nfat):
            cputype = struct.unpack_from('>I', data, 8 + idx * 20)[0]
            if cputype == MACHO_CPU_TYPE_ARM64:
                return
        raise ValueError('expected_MachO_ARM64')
    raise ValueError('expected_MachO_ARM64')


def check_notices(relative: set[str], read, doc_prefix: str, *,
                  client_licenses: frozenset[str] = REQUIRED_CLIENT_LICENSES) -> None:
    lic_path = f'{doc_prefix}/LICENSE'
    if lic_path not in relative or not read(lic_path, 100000).startswith(b'Mozilla Public License Version 2.0'):
        raise ValueError('project_license_is_not_MPL_2_0')
    for name in REQUIRED_DOC_FILES:
        path = f'{doc_prefix}/{name}'
        if path not in relative or not read(path, 100000).strip():
            raise ValueError(f'missing_or_empty_doc:{name}')
    for lic_name in sorted(client_licenses):
        path = f'{doc_prefix}/licenses/client/{lic_name}'
        if path not in relative or not read(path, 100000).strip():
            raise ValueError(f'missing_client_license:{lic_name}')


def check_desktop_payload(relative: set[str], read, platform: str, *,
                          without_camoufox: bool, mode_fn=None) -> None:
    is_win = platform == 'windows-x64'
    client_exe = 'ais2api-client.exe' if is_win else 'ais2api-client'
    core_exe = 'bin/ais2api.exe' if is_win else 'bin/ais2api'

    required = {
        client_exe,
        core_exe,
        'bin/browser/bridge.js',
        'bin/runtime-manifest.json',
        'bin/userscript/ais2api-cookie.user.js',
    }
    if not required.issubset(relative):
        raise ValueError('missing_client_runtime_assets')
    if not any(name.startswith('share/ais2api/schemas/') for name in relative):
        raise ValueError('missing_schemas')
    if not any(name.startswith('share/licenses/ais2api-dependencies/') and name.endswith('/copyright')
               for name in relative):
        raise ValueError('missing_dependency_licenses')

    # Forbidden stray libraries under bin/ (outside bin/camoufox-runtime/)
    for name in relative:
        if name.startswith('bin/') and not name.startswith('bin/camoufox-runtime/'):
            if BIN_FORBIDDEN_LIB.search(name):
                raise ValueError('unexpected_bundled_library_in_bin')

    check_notices(relative, read, 'share/doc/ais2api')

    client_bytes = read(client_exe, 250_000_000)
    core_bytes = read(core_exe, 250_000_000)
    if is_win:
        check_pe64_x86_64(client_bytes)
        check_pe64_x86_64(core_bytes)
    else:
        expected_mach = EM_X86_64 if platform == 'linux-x64' else EM_AARCH64
        parse_elf64(client_bytes, expected_mach)
        core_elf = parse_elf64(core_bytes, expected_mach)
        check_elf_stripped(core_elf)
        if mode_fn is not None:
            if not (mode_fn(client_exe) & 0o100):
                raise ValueError('client_executable_not_executable')
            if not (mode_fn(core_exe) & 0o100):
                raise ValueError('core_executable_not_executable')

    check_build_mode(core_bytes, dev=False)

    camoufox_files = {name for name in relative if name.startswith('bin/camoufox-runtime/')}
    if without_camoufox:
        if camoufox_files:
            raise ValueError('unexpected_camoufox_when_without_camoufox')
    else:
        if not camoufox_files:
            raise ValueError('missing_bundled_camoufox_runtime')
        manifest = json.loads(read('bin/runtime-manifest.json', 200_000))
        check_camoufox(camoufox_files, relative, read, manifest, platform, mode=mode_fn)
        camo_notice = 'share/doc/ais2api/licenses/camoufox/SOURCE_AND_LICENSE.txt'
        if camo_notice not in relative or not read(camo_notice, 100_000).strip():
            raise ValueError('missing_camoufox_source_notice')


def find_7z_cli() -> str:
    for name in ('7z', '7zz'):
        found = shutil.which(name)
        if found:
            return found
    win_default = Path(r'C:\Program Files\7-Zip\7z.exe')
    if win_default.is_file():
        return str(win_default)
    raise RuntimeError('7z_cli_not_found')


def parse_7z_slt(output: str) -> list[dict[str, str]]:
    entries: list[dict[str, str]] = []
    current: dict[str, str] = {}
    in_body = False
    for line in output.splitlines():
        if line.strip() == '----------':
            in_body = True
            continue
        if not in_body:
            continue
        if not line.strip():
            if current:
                entries.append(current)
                current = {}
            continue
        if ' = ' in line:
            key, value = line.split(' = ', 1)
            current[key.strip()] = value.strip()
    if current:
        entries.append(current)
    return entries


def check_7z(path: Path, *, without_camoufox: bool) -> int:
    seven_zip = find_7z_cli()
    listed = subprocess.run([seven_zip, 'l', '-slt', str(path)], capture_output=True, text=True, check=False)
    if listed.returncode != 0:
        raise ValueError('invalid_7z_archive')
    entries = parse_7z_slt(listed.stdout)
    roots: set[str] = set()
    relative: set[str] = set()
    original: dict[str, str] = {}
    for entry in entries:
        raw_path = entry.get('Path', '')
        if not raw_path:
            continue
        folder = entry.get('Folder', '-') == '+'
        attrs = entry.get('Attributes', '')
        if folder or attrs.startswith('D'):
            continue
        if 'l' in attrs or entry.get('Symbolic Link'):
            raise ValueError('archive_contains_links')
        normalized = raw_path.replace('\\', '/')
        if ':' in normalized or normalized.startswith('/') or '..' in PurePosixPath(normalized).parts:
            raise ValueError('unsafe_archive_entry')
        pure = PurePosixPath(normalized)
        if len(pure.parts) < 2:
            raise ValueError('unsafe_or_unrooted_archive_entry')
        if FORBIDDEN_PARTS.intersection(pure.parts):
            raise ValueError('private_or_build_files_in_archive')
        if FORBIDDEN_EXTENSIONS.search(pure.name):
            raise ValueError('forbidden_build_artifact_in_archive')
        roots.add(pure.parts[0])
        rel = PurePosixPath(*pure.parts[1:]).as_posix()
        if rel in relative:
            raise ValueError('duplicate_normalized_archive_member')
        relative.add(rel)
        original[rel] = raw_path
    if len(roots) != 1:
        raise ValueError('archive_must_have_one_root')
    if 'portable.flag' not in relative:
        raise ValueError('missing_portable_flag_in_7z')

    cache: dict[str, bytes] = {}

    def read(rel_name: str, limit: int | None = None) -> bytes:
        if rel_name not in cache:
            orig = original[rel_name]
            res = subprocess.run([seven_zip, 'x', '-so', str(path), orig], capture_output=True, check=False)
            if res.returncode != 0:
                raise ValueError(f'failed_7z_read:{rel_name}')
            cache[rel_name] = res.stdout
        data = cache[rel_name]
        return data if limit is None else data[:limit]

    check_desktop_payload(relative, read, 'windows-x64', without_camoufox=without_camoufox)
    return len(relative)


def check_msi(path: Path, *, without_camoufox: bool) -> int:
    data = path.read_bytes()
    if len(data) < 512 or data[:8] != CFB_MAGIC:
        raise ValueError('invalid_msi_cfb_header')
    if b'WiX Toolset' not in data or b'5.0.2' not in data:
        raise ValueError('missing_wix_5_0_2_marker')
    for forbidden in MSI_FORBIDDEN_MARKERS:
        if forbidden in data:
            raise ValueError(f'forbidden_marker_in_msi:{forbidden.decode("ascii")}')
    required_markers = [
        b'ais2api-client.exe',
        b'ais2api.exe',
        b'LICENSE',
        b'SOURCE_OFFER.md',
        b'THIRD_PARTY_NOTICES.md',
    ]
    if not without_camoufox:
        required_markers.extend([b'camoufox.exe', b'.ais2api-runtime.json', b'SOURCE_AND_LICENSE.txt'])
    for marker in required_markers:
        if marker not in data:
            raise ValueError(f'missing_msi_payload_marker:{marker.decode("ascii")}')
    return len(required_markers)


def check_linux_targz(path: Path, platform: str, *, without_camoufox: bool) -> int:
    with tarfile.open(path, 'r:gz') as tar:
        roots: set[str] = set()
        relative: set[str] = set()
        members: dict[str, tarfile.TarInfo] = {}
        for member in tar.getmembers():
            if member.isdir():
                continue
            if not (member.isfile() or member.issym()):
                raise ValueError('archive_contains_special_files')
            if member.issym():
                link_target = PurePosixPath(member.linkname)
                if link_target.is_absolute() or '..' in link_target.parts:
                    raise ValueError('unsafe_archive_symlink')
            clean = validate_safe_relpath(member.name)
            pure = PurePosixPath(clean)
            if len(pure.parts) < 2:
                raise ValueError('unsafe_or_unrooted_archive_entry')
            roots.add(pure.parts[0])
            rel = PurePosixPath(*pure.parts[1:]).as_posix()
            if rel in relative:
                raise ValueError('duplicate_normalized_archive_member')
            relative.add(rel)
            members[rel] = member
        if len(roots) != 1:
            raise ValueError('archive_must_have_one_root')
        if 'portable.flag' in relative:
            raise ValueError('unexpected_portable_flag_in_targz')
        for req_script in ('ais2api-client-launch.sh', 'install-desktop.sh', 'portable.flag.example'):
            if req_script not in relative:
                raise ValueError(f'missing_linux_targz_asset:{req_script}')
        for exec_script in ('ais2api-client-launch.sh', 'install-desktop.sh'):
            if not (members[exec_script].mode & 0o100):
                raise ValueError(f'script_not_executable:{exec_script}')

        def read(rel_name: str, limit: int | None = None) -> bytes:
            fh = tar.extractfile(members[rel_name])
            if fh is None:
                raise ValueError(f'unreadable_tar_member:{rel_name}')
            with fh:
                return fh.read() if limit is None else fh.read(limit)

        check_desktop_payload(
            relative, read, platform,
            without_camoufox=without_camoufox,
            mode_fn=lambda name: members[name].mode,
        )
        return len(relative)


def parse_ar_members(data: bytes) -> dict[str, bytes]:
    if not data.startswith(b'!<arch>\n'):
        raise ValueError('invalid_deb_ar_magic')
    pos = 8
    result: dict[str, bytes] = {}
    while pos < len(data):
        if pos + 60 > len(data):
            raise ValueError('truncated_deb_ar_header')
        header = data[pos:pos + 60]
        if header[58:60] != b'`\n':
            raise ValueError('invalid_deb_ar_entry_trailer')
        name = header[0:16].decode('ascii').strip().rstrip('/')
        size = int(header[48:58].decode('ascii').strip())
        pos += 60
        if pos + size > len(data):
            raise ValueError('truncated_deb_ar_payload')
        result[name] = data[pos:pos + size]
        pos += size
        if pos % 2 == 1:
            pos += 1
    return result


def open_tar_bytes(blob: bytes, member_name: str) -> tarfile.TarFile:
    mode = 'r:'
    if member_name.endswith('.gz'):
        mode = 'r:gz'
    elif member_name.endswith('.xz'):
        mode = 'r:xz'
    elif member_name.endswith('.bz2'):
        mode = 'r:bz2'
    return tarfile.open(fileobj=io.BytesIO(blob), mode=mode)


def check_deb(path: Path, platform: str, *, without_camoufox: bool) -> int:
    ar = parse_ar_members(path.read_bytes())
    if ar.get('debian-binary') != b'2.0\n':
        raise ValueError('invalid_debian_binary_version')
    control_key = next((k for k in ar if k.startswith('control.tar')), None)
    data_key = next((k for k in ar if k.startswith('data.tar')), None)
    if not control_key or not data_key:
        raise ValueError('missing_deb_control_or_data_tar')

    expected_deb_arch = 'amd64' if platform == 'linux-x64' else 'arm64'
    with open_tar_bytes(ar[control_key], control_key) as ctar:
        control_member = next(
            (m for m in ctar.getmembers() if m.isfile() and m.name.lstrip('./') == 'control'),
            None,
        )
        if control_member is None:
            raise ValueError('missing_deb_control_file')
        control_text = ctar.extractfile(control_member).read().decode('utf-8')

    fields: dict[str, str] = {}
    last_key = None
    for line in control_text.splitlines():
        if line.startswith((' ', '\t')) and last_key:
            fields[last_key] += ' ' + line.strip()
        elif ':' in line:
            k, v = line.split(':', 1)
            last_key = k.strip()
            fields[last_key] = v.strip()
    if fields.get('Package') != 'ais2api-client':
        raise ValueError('unexpected_deb_package_name')
    if fields.get('Architecture') != expected_deb_arch:
        raise ValueError('unexpected_deb_architecture')
    depends = fields.get('Depends', '')
    if 'libicu' not in depends or 'libgtk-3' not in depends:
        raise ValueError('missing_deb_icu_or_gtk3_depends')

    with open_tar_bytes(ar[data_key], data_key) as dtar:
        all_paths: set[str] = set()
        opt_relative: set[str] = set()
        opt_members: dict[str, tarfile.TarInfo] = {}
        for member in dtar.getmembers():
            if member.isdir():
                continue
            if not (member.isfile() or member.issym()):
                raise ValueError('archive_contains_special_files')
            clean = validate_safe_relpath(member.name, allow_leading_dot_slash=True)
            if PurePosixPath(clean).name == 'portable.flag':
                raise ValueError('unexpected_portable_flag_in_deb')
            all_paths.add(clean)
            if clean.startswith('opt/ais2api-client/'):
                rel = clean[len('opt/ais2api-client/'):]
                opt_relative.add(rel)
                opt_members[rel] = member

        if 'usr/bin/ais2api-client' not in all_paths:
            raise ValueError('missing_deb_usr_bin_launcher')
        if 'usr/share/applications/ais2api-client.desktop' not in all_paths:
            raise ValueError('missing_deb_desktop_entry')
        if 'ais2api-client-launch.sh' not in opt_relative or not (opt_members['ais2api-client-launch.sh'].mode & 0o100):
            raise ValueError('missing_or_nonexec_deb_launch_script')

        def read(rel_name: str, limit: int | None = None) -> bytes:
            fh = dtar.extractfile(opt_members[rel_name])
            if fh is None:
                raise ValueError(f'unreadable_deb_member:{rel_name}')
            with fh:
                return fh.read() if limit is None else fh.read(limit)

        check_desktop_payload(
            opt_relative, read, platform,
            without_camoufox=without_camoufox,
            mode_fn=lambda name: opt_members[name].mode,
        )
        return len(all_paths)


def check_appimage(path: Path, platform: str, *, without_camoufox: bool) -> int:
    expected_mach = EM_X86_64 if platform == 'linux-x64' else EM_AARCH64
    with path.open('rb') as handle:
        head = handle.read(4 * 1024 * 1024)
    if len(head) < 128:
        raise ValueError('truncated_appimage')
    parse_elf64(head, expected_mach)
    if head[8:11] != b'AI\x02':
        raise ValueError('missing_appimage_type2_magic')

    # The type 2 runtime mounts the SquashFS image that starts where its own ELF image ends, right
    # after the section header table. Searching for the magic instead can stop inside the runtime:
    # runtime-x86_64 itself contains the bytes "hsqs".
    shoff = struct.unpack_from('<Q', head, 40)[0]
    shentsize, shnum = struct.unpack_from('<HH', head, 58)
    sq_offset = shoff + shentsize * shnum
    with path.open('rb') as handle:
        handle.seek(sq_offset)
        sq_buf = handle.read(96)
    if len(sq_buf) < 96 or sq_buf[:4] != SQUASHFS_MAGIC:
        raise ValueError('missing_appimage_squashfs_superblock')
    magic, inodes, _mtime, block_size, _frag, _comp, _block_log, _flags, _id_cnt, ver_major, ver_minor = (
        struct.unpack_from('<4sIIIIHHHHHH', sq_buf, 0)
    )
    if magic != SQUASHFS_MAGIC or ver_major != 4 or ver_minor != 0 or inodes == 0 or block_size == 0:
        raise ValueError('invalid_appimage_squashfs_superblock')

    # Deep inspection when unsquashfs is available on the host (e.g. Linux CI)
    unsquashfs = shutil.which('unsquashfs')
    if unsquashfs:
        with tempfile.TemporaryDirectory(prefix='ais2api-chk-appimage-') as td:
            extract_dir = Path(td) / 'root'
            res = subprocess.run(
                [unsquashfs, '-o', str(sq_offset), '-d', str(extract_dir), str(path)],
                capture_output=True, text=True, check=False,
            )
            if res.returncode == 0 and extract_dir.is_dir():
                if not (extract_dir / 'AppRun').is_file():
                    raise ValueError('missing_appimage_apprun')
                if not (extract_dir / 'ais2api-client.desktop').is_file():
                    raise ValueError('missing_appimage_desktop')
                lib_root = extract_dir / 'usr' / 'lib' / 'ais2api-client'
                if not lib_root.is_dir():
                    raise ValueError('missing_appimage_payload_dir')
                relative: set[str] = set()
                for item in lib_root.rglob('*'):
                    if item.is_dir():
                        continue
                    rel = validate_safe_relpath(item.relative_to(lib_root).as_posix())
                    if PurePosixPath(rel).name == 'portable.flag':
                        raise ValueError('unexpected_portable_flag_in_appimage')
                    relative.add(rel)
                check_desktop_payload(
                    relative,
                    lambda name, limit=None: (
                        (lib_root / name).read_bytes()[:limit] if limit is not None else (lib_root / name).read_bytes()
                    ),
                    platform,
                    without_camoufox=without_camoufox,
                    mode_fn=lambda name: (lib_root / name).stat().st_mode,
                )
                return len(relative)
    return inodes


def check_macos_bundle_dir(dmg_root: Path, *, verify_codesign: bool = False) -> int:
    app_dir = dmg_root / 'ais2api-client.app'
    if not app_dir.is_dir():
        raise ValueError('missing_macos_app_bundle')
    readme = dmg_root / 'README-macOS.txt'
    if not readme.is_file() or 'xattr -cr' not in readme.read_text(encoding='utf-8', errors='replace'):
        raise ValueError('missing_macos_gatekeeper_readme')

    plist_path = app_dir / 'Contents' / 'Info.plist'
    if not plist_path.is_file():
        raise ValueError('missing_macos_info_plist')
    plist = plistlib.loads(plist_path.read_bytes())
    if plist.get('CFBundleIdentifier') != 'io.github.mananekoha114.ais2api.client':
        raise ValueError('unexpected_macos_bundle_identifier')

    main_exe = app_dir / 'Contents' / 'MacOS' / 'ais2api-client'
    if not main_exe.is_file():
        raise ValueError('missing_macos_client_executable')
    check_macho_arm64(main_exe.read_bytes())

    all_files: set[str] = set()
    for item in app_dir.rglob('*'):
        if item.is_dir():
            continue
        rel = validate_safe_relpath(item.relative_to(app_dir).as_posix())
        parts = PurePosixPath(rel).parts
        if 'camoufox-runtime' in parts or PurePosixPath(rel).name in {'ais2api', 'ais2api.exe', 'portable.flag'}:
            raise ValueError('unexpected_server_binary_in_macos_app')
        all_files.add(rel)

    check_notices(
        all_files,
        lambda name, limit=None: (
            (app_dir / name).read_bytes()[:limit] if limit is not None else (app_dir / name).read_bytes()
        ),
        'Contents/Resources/share/doc/ais2api',
    )

    if verify_codesign:
        res = subprocess.run(['codesign', '--verify', '--deep', '--strict', str(app_dir)],
                             capture_output=True, text=True, check=False)
        if res.returncode != 0:
            raise ValueError('macos_codesign_verify_failed')
    return len(all_files)


def check_dmg(path: Path) -> int:
    size = path.stat().st_size
    if size < 512:
        raise ValueError('truncated_dmg_file')
    with path.open('rb') as handle:
        handle.seek(size - 512)
        trailer = handle.read(512)
    if trailer[:4] != DMG_KOLY_MAGIC:
        raise ValueError('missing_dmg_koly_trailer')
    version, header_size = struct.unpack_from('>II', trailer, 4)
    if version != 4 or header_size != 512:
        raise ValueError('invalid_dmg_koly_trailer')

    if sys.platform == 'darwin' and shutil.which('hdiutil'):
        with tempfile.TemporaryDirectory(prefix='ais2api-dmg-mnt-') as td:
            mnt = Path(td) / 'mnt'
            mnt.mkdir()
            attach = subprocess.run(
                ['hdiutil', 'attach', '-readonly', '-nobrowse', '-mountpoint', str(mnt), str(path)],
                capture_output=True, text=True, check=False,
            )
            if attach.returncode != 0:
                raise ValueError('failed_to_mount_dmg')
            try:
                return check_macos_bundle_dir(mnt, verify_codesign=True)
            finally:
                subprocess.run(['hdiutil', 'detach', str(mnt), '-force'], capture_output=True, check=False)
    return 1


def check_apk_signing_block(data: bytes) -> set[int]:
    """Parse APK Signing Block (v2/v3) preceding the ZIP Central Directory."""
    search_start = max(0, len(data) - 65557)
    eocd_pos = data.rfind(b'PK\x05\x06', search_start)
    if eocd_pos < 0 or eocd_pos + 22 > len(data):
        raise ValueError('missing_apk_zip_eocd')
    cd_offset = struct.unpack_from('<I', data, eocd_pos + 16)[0]
    if cd_offset < 32 or cd_offset > eocd_pos:
        raise ValueError('invalid_apk_central_directory_offset')
    if data[cd_offset - 16:cd_offset] != APK_SIG_BLOCK_MAGIC:
        raise ValueError('missing_apk_sig_block_42')
    size_footer = struct.unpack_from('<Q', data, cd_offset - 24)[0]
    block_start = cd_offset - size_footer - 8
    if block_start < 0 or size_footer < 24:
        raise ValueError('invalid_apk_sig_block_size')
    size_header = struct.unpack_from('<Q', data, block_start)[0]
    if size_header != size_footer:
        raise ValueError('apk_sig_block_size_mismatch')

    pos = block_start + 8
    pairs_end = cd_offset - 24
    scheme_ids: set[int] = set()
    while pos < pairs_end:
        if pos + 12 > pairs_end:
            raise ValueError('truncated_apk_sig_pair')
        pair_len = struct.unpack_from('<Q', data, pos)[0]
        if pair_len < 4 or pos + 8 + pair_len > pairs_end:
            raise ValueError('invalid_apk_sig_pair_length')
        scheme_id = struct.unpack_from('<I', data, pos + 8)[0]
        scheme_ids.add(scheme_id)
        pos += 8 + pair_len
    if not (scheme_ids & {APK_V2_SCHEME_ID, APK_V3_SCHEME_ID}):
        raise ValueError('missing_apk_v2_or_v3_signature')
    return scheme_ids


def check_apk(path: Path) -> int:
    raw = path.read_bytes()
    check_apk_signing_block(raw)

    with zipfile.ZipFile(io.BytesIO(raw), 'r') as zf:
        entries: set[str] = set()
        orig: dict[str, zipfile.ZipInfo] = {}
        for info in zf.infolist():
            if info.is_dir():
                continue
            mode = info.external_attr >> 16
            if stat.S_ISLNK(mode):
                raise ValueError('archive_contains_links')
            clean = validate_safe_relpath(info.filename)
            if clean in entries:
                raise ValueError('duplicate_normalized_archive_member')
            entries.add(clean)
            orig[clean] = info

        if 'AndroidManifest.xml' not in entries or orig['AndroidManifest.xml'].file_size == 0:
            raise ValueError('missing_android_manifest')
        if 'lib/arm64-v8a/libc++_shared.so' in entries:
            raise ValueError('unexpected_libcxx_shared_in_apk')

        so_path = 'lib/arm64-v8a/libais2api_exec.so'
        if so_path not in entries:
            raise ValueError('missing_android_native_gateway_so')
        so_bytes = zf.read(orig[so_path])

        elf_info = parse_elf64(so_bytes, EM_AARCH64)
        check_elf_stripped(elf_info)
        if not elf_info['pt_load_aligns'] or any(align < 0x4000 for align in elf_info['pt_load_aligns']):
            raise ValueError('android_so_not_16kb_aligned')

        rt = elf_runtime(so_bytes)
        if rt['interpreter'] != '/system/bin/linker64':
            raise ValueError('wrong_android_interpreter')
        if not set(rt['needed']).issubset(ANDROID_LIBRARIES):
            raise ValueError('unexpected_android_so_dependency')
        check_build_mode(so_bytes, dev=False)

        def read(rel_name: str, limit: int | None = None) -> bytes:
            data = zf.read(orig[rel_name])
            return data if limit is None else data[:limit]

        check_notices(entries, read, 'assets/notices/share/doc/ais2api',
                      client_licenses=REQUIRED_ANDROID_LICENSES)
        return len(entries)


def infer_platform(path: Path) -> str:
    name = path.name
    if '-Windows-AMD64.' in name or name.endswith(('.7z', '.msi')):
        return 'windows-x64'
    if '-Linux-ARM64.' in name:
        return 'linux-arm64'
    if '-Linux-X64.' in name or name.endswith(('.tar.gz', '.deb', '.AppImage')):
        return 'linux-x64'
    if '-macOS-ARM64.' in name or name.endswith('.dmg'):
        return 'macos-arm64'
    if '-Android-ARM64.' in name or name.endswith('.apk'):
        return 'android-arm64'
    raise ValueError(f'unable_to_infer_platform:{name}')


def check_package(path: Path, *, platform: str | None = None, without_camoufox: bool = False) -> int:
    if not path.is_file():
        raise FileNotFoundError(str(path))
    verify_sha256_sidecar(path)
    target_platform = platform or infer_platform(path)

    name = path.name
    if name.endswith('.7z'):
        count = check_7z(path, without_camoufox=without_camoufox)
    elif name.endswith('.msi'):
        count = check_msi(path, without_camoufox=without_camoufox)
    elif name.endswith('.tar.gz'):
        count = check_linux_targz(path, target_platform, without_camoufox=without_camoufox)
    elif name.endswith('.deb'):
        count = check_deb(path, target_platform, without_camoufox=without_camoufox)
    elif name.endswith('.AppImage'):
        count = check_appimage(path, target_platform, without_camoufox=without_camoufox)
    elif name.endswith('.dmg'):
        count = check_dmg(path)
    elif name.endswith('.apk'):
        count = check_apk(path)
    else:
        raise ValueError(f'unsupported_client_package_format:{name}')

    print(f'Client package verified ({target_platform}): {path.name} ({count} checked items, SHA-256 matches)')
    return 0


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        '--platform',
        choices=['windows-x64', 'linux-x64', 'linux-arm64', 'macos-arm64', 'android-arm64'],
        default=None,
        help='Explicit target platform (defaults to filename inference)',
    )
    parser.add_argument(
        '--without-camoufox',
        action='store_true',
        help='Validate a dev package built with --without-camoufox',
    )
    parser.add_argument('artifact', type=Path)
    args = parser.parse_args(argv)
    try:
        return check_package(args.artifact, platform=args.platform, without_camoufox=args.without_camoufox)
    except Exception as exc:
        print(f'Client package validation failed: {type(exc).__name__}: {exc}', file=sys.stderr)
        return 1


if __name__ == '__main__':
    sys.exit(main())
