#!/usr/bin/env python3
# Copyright (c) 2026 Mana Nekoha (mananekoha114)
# SPDX-License-Identifier: MPL-2.0
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.
"""Offline unit tests for scripts/check-client-package.py across all 7 formats."""
from __future__ import annotations

import contextlib
import errno
import hashlib
import importlib.util
import io
import json
import os
from pathlib import Path
import plistlib
import shutil
import struct
import subprocess
import tarfile
import tempfile
import unittest
from unittest import mock
import zipfile

ROOT = Path(__file__).resolve().parent.parent
_spec = importlib.util.spec_from_file_location('client_pkg_check', ROOT / 'scripts/check-client-package.py')
checker = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(checker)

MANIFEST = json.loads((ROOT / 'runtime-manifest.json').read_text(encoding='utf-8'))
MPL_BYTES = (ROOT / 'LICENSE').read_bytes()


def write_sha256(path: Path, *, crlf: bool = False, bad_hash: bool = False, wrong_name: bool = False) -> Path:
    digest = hashlib.sha256(path.read_bytes()).hexdigest()
    if bad_hash:
        digest = ('0' if digest[0] != '0' else '1') + digest[1:]
    name = 'other.bin' if wrong_name else path.name
    sep = '\r\n' if crlf else '\n'
    sidecar = Path(f'{path}.sha256')
    sidecar.write_bytes(f'{digest}  {name}{sep}'.encode('utf-8'))
    return sidecar


def make_pe(*, machine: int = 0x8664, opt_magic: int = 0x020B, mode: bytes | None = b'release') -> bytes:
    """Minimal synthetic PE32/PE32+ binary."""
    buf = bytearray(0x200)
    buf[0:2] = b'MZ'
    pe_off = 0x80
    struct.pack_into('<I', buf, 0x3C, pe_off)
    buf[pe_off:pe_off + 4] = b'PE\x00\x00'
    struct.pack_into('<H', buf, pe_off + 4, machine)
    struct.pack_into('<H', buf, pe_off + 20, 0xF0)  # SizeOfOptionalHeader
    struct.pack_into('<H', buf, pe_off + 24, opt_magic)
    return bytes(buf) + (checker.BUILD_TAG + mode if mode else b'')


def make_elf(*, machine: int = 183, interpreter: str = '/system/bin/linker64',
             needed: tuple[str, ...] = ('libc.so', 'libdl.so', 'libm.so'),
             pt_load_align: int = 0x4000, with_debug_info: bool = False,
             mode: bytes | None = b'release', appimage_magic: bool = False) -> bytes:
    """Minimal synthetic ELF64 binary with real PT_LOAD/PT_INTERP/PT_DYNAMIC and optional section headers."""
    data = bytearray(0x600)
    data[:16] = b'\x7fELF\x02\x01\x01' + bytes(9)
    if appimage_magic:
        data[8:11] = b'AI\x02'

    base = 0x400000
    interp_off = 0x180
    dyn_off = 0x200
    str_off = 0x300
    shstr_off = 0x400
    shdr_off = 0x480

    loader = interpreter.encode('ascii') + b'\0'
    dynstr = b'\0'
    needed_offs = []
    for lib in needed:
        needed_offs.append(len(dynstr))
        dynstr += lib.encode('ascii') + b'\0'
    dyn_entries = [(1, off) for off in needed_offs] + [(5, base + str_off), (10, len(dynstr)), (0, 0)]

    # Build section headers (null, .shstrtab, optional .debug_info)
    shstr = b'\0.shstrtab\0'
    debug_name_off = len(shstr)
    if with_debug_info:
        shstr += b'.debug_info\0'
    shnum = 3 if with_debug_info else 2

    struct.pack_into(
        '<HHIQQQIHHHHHH', data, 16,
        3, machine, 1, 0, 64, shdr_off, 0, 64, 56, 3, 64, shnum, 1,
    )
    struct.pack_into('<IIQQQQQQ', data, 64, 1, 5, 0, base, base, 0x400, 0x400, pt_load_align)
    struct.pack_into('<IIQQQQQQ', data, 120, 3, 4, interp_off, base + interp_off, 0, len(loader), len(loader), 1)
    struct.pack_into(
        '<IIQQQQQQ', data, 176, 2, 6, dyn_off, base + dyn_off, 0, 16 * len(dyn_entries), 16 * len(dyn_entries), 8,
    )
    data[interp_off:interp_off + len(loader)] = loader
    data[str_off:str_off + len(dynstr)] = dynstr
    for idx, entry in enumerate(dyn_entries):
        struct.pack_into('<qQ', data, dyn_off + 16 * idx, *entry)

    data[shstr_off:shstr_off + len(shstr)] = shstr
    # Section 1: .shstrtab (name offset 1)
    struct.pack_into('<IIQQQQIIQQ', data, shdr_off + 64, 1, 3, 0, 0, shstr_off, len(shstr), 0, 0, 1, 0)
    if with_debug_info:
        struct.pack_into('<IIQQQQIIQQ', data, shdr_off + 128, debug_name_off, 1, 0, 0, 0, 0, 0, 0, 1, 0)

    return bytes(data) + (checker.BUILD_TAG + mode if mode else b'')


def make_macho(*, cputype: int = 0x0100000C) -> bytes:
    buf = bytearray(64)
    struct.pack_into('<IIII', buf, 0, 0xFEEDFACF, cputype, 0, 2)
    return bytes(buf)


def desktop_fixture_files(platform: str, *, with_camoufox: bool = True, core_mode: bytes = b'release',
                          core_debug: bool = False, wrong_arch: bool = False) -> dict[str, bytes]:
    is_win = platform == 'windows-x64'
    files: dict[str, bytes] = {
        'bin/browser/bridge.js': b'// bridge\n',
        'bin/runtime-manifest.json': json.dumps(MANIFEST).encode('utf-8'),
        'bin/userscript/ais2api-cookie.user.js': b'// userscript\n',
        'share/ais2api/schemas/config.schema.json': b'{}\n',
        'share/licenses/ais2api-dependencies/zlib/copyright': b'zlib license\n',
        'share/doc/ais2api/LICENSE': MPL_BYTES,
        'share/doc/ais2api/NOTICE': b'ais2api notice\n',
        'share/doc/ais2api/SOURCE_OFFER.md': b'https://github.com/mananekoha114/ais2api https://github.com/daijro/camoufox\n',
        'share/doc/ais2api/THIRD_PARTY_NOTICES.md': b'third party notices\n',
    }
    for lic in checker.REQUIRED_CLIENT_LICENSES:
        files[f'share/doc/ais2api/licenses/client/{lic}'] = f'{lic} text\n'.encode('utf-8')

    if is_win:
        mach = 0x014C if wrong_arch else 0x8664
        files['ais2api-client.exe'] = make_pe(machine=mach, mode=None)
        files['libSkiaSharp.dll'] = make_pe(machine=0x8664, mode=None)
        files['bin/ais2api.exe'] = make_pe(machine=mach, mode=core_mode)
    else:
        mach = 183 if platform == 'linux-arm64' else 62
        if wrong_arch:
            mach = 62 if mach == 183 else 183
        files['ais2api-client'] = make_elf(machine=mach, interpreter='/lib64/ld-linux-x86-64.so.2', mode=None)
        files['libSkiaSharp.so'] = b'\x7fELF' + b'\x00' * 60
        files['bin/ais2api'] = make_elf(
            machine=mach, interpreter='/lib64/ld-linux-x86-64.so.2',
            with_debug_info=core_debug, mode=core_mode,
        )

    if with_camoufox:
        pin = MANIFEST['camoufox']
        ver = pin['version']
        sha = pin['artifacts'][platform]['sha256']
        prefix = f'bin/camoufox-runtime/{ver}-{platform}/'
        marker = {
            'browser': 'camoufox',
            'browser_version': ver,
            'platform': platform,
            'sha256': sha,
            'skipped': ['crashreporter'],
            'kept': ['camoufox.exe' if is_win else 'camoufox-bin'],
        }
        files[prefix + '.ais2api-runtime.json'] = json.dumps(marker).encode('utf-8')
        files[prefix + ('camoufox.exe' if is_win else 'camoufox-bin')] = b'camoufox-binary'
        files['share/doc/ais2api/licenses/camoufox/SOURCE_AND_LICENSE.txt'] = b'https://github.com/daijro/camoufox\n'
    return files


def build_ar_archive(members: list[tuple[str, bytes]]) -> bytes:
    out = bytearray(b'!<arch>\n')
    for name, payload in members:
        header = (
            f'{name:<16}'
            f'{"0":<12}'
            f'{"0":<6}'
            f'{"0":<6}'
            f'{"100644":<8}'
            f'{len(payload):<10}'
            '`\n'
        ).encode('ascii')
        out.extend(header)
        out.extend(payload)
        if len(payload) % 2 == 1:
            out.append(ord('\n'))
    return bytes(out)


def build_tar_bytes(files: dict[str, bytes], executables: set[str], symlinks: dict[str, str] | None = None,
                    mode: str = 'w:xz') -> bytes:
    buf = io.BytesIO()
    with tarfile.open(fileobj=buf, mode=mode) as tar:
        for name, content in files.items():
            info = tarfile.TarInfo(name)
            info.size = len(content)
            info.mode = 0o755 if name in executables else 0o644
            tar.addfile(info, io.BytesIO(content))
        for link_name, target in (symlinks or {}).items():
            info = tarfile.TarInfo(link_name)
            info.type = tarfile.SYMTYPE
            info.linkname = target
            info.mode = 0o777
            tar.addfile(info)
    return buf.getvalue()


def inject_apk_signing_block(zip_bytes: bytes, *, scheme_ids: tuple[int, ...] = (0x7109871A, 0xF05368C0),
                             corrupt_magic: bool = False) -> bytes:
    eocd_pos = zip_bytes.rfind(b'PK\x05\x06')
    assert eocd_pos >= 0
    cd_offset = struct.unpack_from('<I', zip_bytes, eocd_pos + 16)[0]

    pairs = bytearray()
    for sid in scheme_ids:
        val = b'sig-payload'
        pairs.extend(struct.pack('<QI', 4 + len(val), sid))
        pairs.extend(val)

    magic = b'BAD Sig Block 42' if corrupt_magic else b'APK Sig Block 42'
    size_field = len(pairs) + 8 + 16
    block = struct.pack('<Q', size_field) + bytes(pairs) + struct.pack('<Q', size_field) + magic

    new_cd_offset = cd_offset + len(block)
    tail = bytearray(zip_bytes[cd_offset:])
    tail_eocd = tail.rfind(b'PK\x05\x06')
    struct.pack_into('<I', tail, tail_eocd + 16, new_cd_offset)
    return zip_bytes[:cd_offset] + block + bytes(tail)


class ClientPackageValidatorTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(dir=os.environ.get('TMPDIR'))
        self.addCleanup(self.temp.cleanup)
        self.tmp = Path(self.temp.name)

    def _run_ok(self, path: Path, **kwargs):
        with contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(checker.check_package(path, **kwargs), 0)

    def _run_fail(self, path: Path, expected: str, **kwargs):
        with self.assertRaises(ValueError) as ctx:
            checker.check_package(path, **kwargs)
        self.assertIn(expected, str(ctx.exception))

    def test_required_client_licenses_exist_in_repository(self):
        # Packages copy licenses/client/ verbatim, so every required notice must be checked in.
        license_dir = ROOT / 'licenses' / 'client'
        for lic in sorted(checker.REQUIRED_CLIENT_LICENSES | checker.REQUIRED_ANDROID_LICENSES):
            self.assertTrue((license_dir / lic).is_file(), f'licenses/client/{lic} is missing')
        self.assertIn('Fluent-System-Icons-LICENSE.txt', checker.REQUIRED_CLIENT_LICENSES)
        self.assertIn('Fluent-System-Icons-LICENSE.txt', checker.REQUIRED_ANDROID_LICENSES)

    # --- SHA-256 sidecar tests ---
    def test_sha256_sidecar_enforces_lf_and_exact_digest(self):
        msi = self._make_msi_file()
        write_sha256(msi, crlf=True)
        self._run_fail(msi, 'sha256_sidecar_requires_lf')
        write_sha256(msi, bad_hash=True)
        self._run_fail(msi, 'archive_checksum_mismatch')
        write_sha256(msi, wrong_name=True)
        self._run_fail(msi, 'sha256_sidecar_filename_mismatch')

    # --- MSI tests ---
    def _make_msi_file(self, *, extra: bytes = b'', drop: bytes | None = None,
                       wix_marker: bytes = b'WiX Toolset 5.0.2', name: str = 'ais2api-client-0.2.0-Windows-AMD64.msi') -> Path:
        parts = [
            checker.CFB_MAGIC,
            b'\x00' * 504,
            wix_marker,
            b'\x00ais2api-client.exe\x00ais2api.exe\x00LICENSE\x00SOURCE_OFFER.md\x00THIRD_PARTY_NOTICES.md\x00',
            b'camoufox.exe\x00.ais2api-runtime.json\x00SOURCE_AND_LICENSE.txt\x00',
            extra,
        ]
        blob = b''.join(parts)
        if drop:
            blob = blob.replace(drop, b'X' * len(drop))
        path = self.tmp / name
        path.write_bytes(blob)
        write_sha256(path)
        return path

    def test_msi_valid_and_rejections(self):
        msi = self._make_msi_file()
        self._run_ok(msi)
        self._run_fail(self._make_msi_file(extra=b'portable.flag'), 'forbidden_marker_in_msi:portable.flag')
        self._run_fail(self._make_msi_file(extra=b'config.json'), 'forbidden_marker_in_msi:config.json')
        self._run_fail(self._make_msi_file(wix_marker=b'WiX Toolset 4.0.0'), 'missing_wix_5_0_2_marker')
        msi_no_camo = self._make_msi_file(drop=b'camoufox.exe')
        self._run_fail(msi_no_camo, 'missing_msi_payload_marker:camoufox.exe')
        self._run_ok(msi_no_camo, without_camoufox=True)

    # --- Windows .7z tests (uses 7z CLI when installed) ---
    def test_windows_7z_valid_and_rejections(self):
        try:
            seven_zip = checker.find_7z_cli()
        except RuntimeError:
            self.skipTest('7z CLI not installed')

        def build_7z(files: dict[str, bytes], archive_name: str = 'ais2api-client-0.2.0-Windows-AMD64.7z') -> Path:
            stage = self.tmp / ('stage_' + archive_name.replace('.', '_'))
            if stage.exists():
                shutil.rmtree(stage)
            root_name = 'ais2api-client-0.2.0-Windows-AMD64'
            for rel, content in files.items():
                dst = stage / root_name / rel
                dst.parent.mkdir(parents=True, exist_ok=True)
                dst.write_bytes(content)
            out = self.tmp / archive_name
            if out.exists():
                out.unlink()
            res = subprocess.run([seven_zip, 'a', '-t7z', str(out), root_name], cwd=str(stage), capture_output=True)
            self.assertEqual(res.returncode, 0, res.stderr.decode('utf-8', errors='replace'))
            write_sha256(out)
            return out

        valid = desktop_fixture_files('windows-x64', with_camoufox=True)
        valid['portable.flag'] = b'portable\n'
        self._run_ok(build_7z(valid))

        no_flag = dict(valid)
        del no_flag['portable.flag']
        self._run_fail(build_7z(no_flag, 'noflag.7z'), 'missing_portable_flag_in_7z')

        stray_bin_dll = dict(valid)
        stray_bin_dll['bin/stray.dll'] = b'MZ'
        self._run_fail(build_7z(stray_bin_dll, 'stray.7z'), 'unexpected_bundled_library_in_bin')

        with_pdb = dict(valid)
        with_pdb['ais2api-client.pdb'] = b'pdb'
        self._run_fail(build_7z(with_pdb, 'pdb.7z'), 'forbidden_build_artifact_in_archive')

        wrong_arch = desktop_fixture_files('windows-x64', with_camoufox=True, wrong_arch=True)
        wrong_arch['portable.flag'] = b'portable\n'
        self._run_fail(build_7z(wrong_arch, 'arch.7z'), 'expected_PE_x86_64')

        dev_core = desktop_fixture_files('windows-x64', with_camoufox=True, core_mode=b'dev')
        dev_core['portable.flag'] = b'portable\n'
        self._run_fail(build_7z(dev_core, 'dev.7z'), 'dev_build_in_release_archive')

    # --- Linux .tar.gz tests ---
    def _make_linux_targz(self, platform: str = 'linux-x64', *, with_camoufox: bool = True,
                          extra: dict[str, bytes] | None = None, core_debug: bool = False,
                          wrong_arch: bool = False, drop_license: str | None = None) -> Path:
        arch_label = 'X64' if platform == 'linux-x64' else 'ARM64'
        root = f'ais2api-client-0.2.0-Linux-{arch_label}'
        files = desktop_fixture_files(platform, with_camoufox=with_camoufox, core_debug=core_debug, wrong_arch=wrong_arch)
        files['ais2api-client-launch.sh'] = b'#!/bin/sh\n'
        files['install-desktop.sh'] = b'#!/bin/sh\n'
        files['portable.flag.example'] = b'# rename to portable.flag\n'
        if drop_license:
            files.pop(drop_license, None)
        if extra:
            files.update(extra)
        execs = {'ais2api-client', 'bin/ais2api', 'ais2api-client-launch.sh', 'install-desktop.sh'}
        for k in files:
            if k.endswith('/camoufox-bin'):
                execs.add(k)
        out = self.tmp / f'{root}.tar.gz'
        with tarfile.open(out, 'w:gz') as tar:
            for rel, content in files.items():
                info = tarfile.TarInfo(f'{root}/{rel}')
                info.size = len(content)
                info.mode = 0o755 if rel in execs else 0o644
                tar.addfile(info, io.BytesIO(content))
        write_sha256(out)
        return out

    def test_linux_targz_x64_and_arm64_and_rejections(self):
        self._run_ok(self._make_linux_targz('linux-x64'))
        self._run_ok(self._make_linux_targz('linux-arm64'))
        self._run_ok(self._make_linux_targz('linux-x64', with_camoufox=False), without_camoufox=True)
        self._run_fail(self._make_linux_targz('linux-x64', with_camoufox=False), 'missing_bundled_camoufox_runtime')
        self._run_fail(self._make_linux_targz('linux-x64', extra={'portable.flag': b'x'}), 'unexpected_portable_flag_in_targz')
        self._run_fail(self._make_linux_targz('linux-x64', extra={'config.json': b'{}'}), 'private_or_build_files_in_archive')
        self._run_fail(self._make_linux_targz('linux-x64', core_debug=True), 'unstripped_elf_debug_info')
        self._run_fail(self._make_linux_targz('linux-arm64', wrong_arch=True), 'unexpected_ELF_architecture')
        self._run_fail(
            self._make_linux_targz('linux-x64', drop_license='share/doc/ais2api/licenses/client/Avalonia-LICENSE.txt'),
            'missing_client_license:Avalonia-LICENSE.txt',
        )

    # --- Linux .deb tests ---
    def _make_deb(self, platform: str = 'linux-x64', *, depends: str | None = None,
                  extra_data: dict[str, bytes] | None = None, with_camoufox: bool = True) -> Path:
        deb_arch = 'amd64' if platform == 'linux-x64' else 'arm64'
        arch_label = 'X64' if platform == 'linux-x64' else 'ARM64'
        dep_line = depends if depends is not None else 'libicu76 | libicu74, libgtk-3-0t64 | libgtk-3-0, libx11-6'
        control = (
            f'Package: ais2api-client\n'
            f'Version: 0.2.0\n'
            f'Architecture: {deb_arch}\n'
            f'Maintainer: Mana Nekoha (mananekoha114)\n'
            f'Depends: {dep_line}\n'
            f'Description: ais2api client\n'
        ).encode('utf-8')
        control_tar = build_tar_bytes({'./control': control}, set(), mode='w:gz')

        payload = desktop_fixture_files(platform, with_camoufox=with_camoufox)
        payload['ais2api-client-launch.sh'] = b'#!/bin/sh\n'
        data_files = {f'./opt/ais2api-client/{k}': v for k, v in payload.items()}
        data_files['./usr/share/applications/ais2api-client.desktop'] = b'[Desktop Entry]\nName=ais2api\n'
        if extra_data:
            data_files.update(extra_data)
        execs = {
            './opt/ais2api-client/ais2api-client',
            './opt/ais2api-client/ais2api-client-launch.sh',
            './opt/ais2api-client/bin/ais2api',
        }
        for k in data_files:
            if k.endswith('/camoufox-bin'):
                execs.add(k)
        data_tar = build_tar_bytes(
            data_files, execs,
            symlinks={'./usr/bin/ais2api-client': '/opt/ais2api-client/ais2api-client-launch.sh'},
            mode='w:xz',
        )
        blob = build_ar_archive([
            ('debian-binary', b'2.0\n'),
            ('control.tar.gz', control_tar),
            ('data.tar.xz', data_tar),
        ])
        out = self.tmp / f'ais2api-client-0.2.0-Linux-{arch_label}.deb'
        out.write_bytes(blob)
        write_sha256(out)
        return out

    def test_linux_deb_valid_and_rejections(self):
        self._run_ok(self._make_deb('linux-x64'))
        self._run_ok(self._make_deb('linux-arm64'))
        self._run_fail(self._make_deb('linux-x64', depends='libx11-6'), 'missing_deb_icu_or_gtk3_depends')
        self._run_fail(
            self._make_deb('linux-x64', extra_data={'./opt/ais2api-client/portable.flag': b'no'}),
            'unexpected_portable_flag_in_deb',
        )

    # --- Linux .AppImage tests ---
    def _make_appimage(self, platform: str = 'linux-x64', *, with_ai2: bool = True, with_sqfs: bool = True,
                       magic_in_runtime: bool = False, gap: bytes = b'') -> Path:
        arch_label = 'X64' if platform == 'linux-x64' else 'ARM64'
        mach = 62 if platform == 'linux-x64' else 183
        stub = bytearray(make_elf(machine=mach, interpreter='/lib64/ld-linux-x86-64.so.2',
                                  appimage_magic=with_ai2, mode=None))
        # Like the type 2 runtime, the stub ends with its section header table.
        shoff = struct.unpack_from('<Q', stub, 40)[0]
        shentsize, shnum = struct.unpack_from('<HH', stub, 58)
        del stub[shoff + shentsize * shnum:]
        if magic_in_runtime:
            # runtime-x86_64 itself contains these bytes, ahead of the real superblock.
            stub[0x340:0x344] = b'hsqs'
        sq = bytearray(96)
        if with_sqfs:
            struct.pack_into('<4sIIIIHHHHHH', sq, 0, b'hsqs', 42, 0, 131072, 0, 4, 17, 0, 1, 4, 0)
        out = self.tmp / f'ais2api-client-0.2.0-Linux-{arch_label}.AppImage'
        out.write_bytes(bytes(stub) + gap + bytes(sq))
        write_sha256(out)
        return out

    def test_appimage_valid_and_rejections(self):
        self._run_ok(self._make_appimage('linux-x64'))
        self._run_ok(self._make_appimage('linux-arm64'))
        self._run_fail(self._make_appimage('linux-x64', with_ai2=False), 'missing_appimage_type2_magic')
        self._run_fail(self._make_appimage('linux-x64', with_sqfs=False), 'missing_appimage_squashfs_superblock')

    def test_appimage_superblock_is_read_where_the_runtime_ends(self):
        # The magic inside the runtime is not the image; the superblock right after the ELF is.
        self._run_ok(self._make_appimage('linux-x64', magic_in_runtime=True))
        # The runtime mounts nothing but the ELF end, so a superblock further on does not count.
        self._run_fail(self._make_appimage('linux-x64', gap=bytes(16)), 'missing_appimage_squashfs_superblock')
        self._run_fail(
            self._make_appimage('linux-x64', magic_in_runtime=True, with_sqfs=False),
            'missing_appimage_squashfs_superblock',
        )

    # --- macOS .dmg and bundle dir tests ---
    def test_macos_dmg_and_bundle_validation(self):
        trailer = bytearray(512)
        struct.pack_into('>4sII', trailer, 0, b'koly', 4, 512)
        dmg = self.tmp / 'ais2api-client-0.2.0-macOS-ARM64.dmg'
        dmg.write_bytes(b'UDZO-payload' + bytes(trailer))
        write_sha256(dmg)
        self._run_ok(dmg)

        bad_dmg = self.tmp / 'bad-macOS-ARM64.dmg'
        bad_dmg.write_bytes(b'\x00' * 1024)
        write_sha256(bad_dmg)
        self._run_fail(bad_dmg, 'missing_dmg_koly_trailer')

        # Test macOS bundle directory checker directly (cross-platform)
        mnt = self.tmp / 'macos_mnt'
        app = mnt / 'ais2api-client.app'
        (app / 'Contents' / 'MacOS').mkdir(parents=True)
        res_doc = app / 'Contents' / 'Resources' / 'share' / 'doc' / 'ais2api'
        (res_doc / 'licenses' / 'client').mkdir(parents=True)
        (mnt / 'README-macOS.txt').write_text('Run: xattr -cr /Applications/ais2api-client.app\n', encoding='utf-8')
        (app / 'Contents' / 'Info.plist').write_bytes(plistlib.dumps({
            'CFBundleIdentifier': 'io.github.mananekoha114.ais2api.client',
            'CFBundleExecutable': 'ais2api-client',
        }))
        (app / 'Contents' / 'MacOS' / 'ais2api-client').write_bytes(make_macho(cputype=0x0100000C))
        (res_doc / 'LICENSE').write_bytes(MPL_BYTES)
        (res_doc / 'NOTICE').write_text('notice\n', encoding='utf-8')
        (res_doc / 'SOURCE_OFFER.md').write_text('source offer\n', encoding='utf-8')
        (res_doc / 'THIRD_PARTY_NOTICES.md').write_text('notices\n', encoding='utf-8')
        for lic in checker.REQUIRED_CLIENT_LICENSES:
            (res_doc / 'licenses' / 'client' / lic).write_text('ok\n', encoding='utf-8')

        self.assertGreater(checker.check_macos_bundle_dir(mnt), 0)

        # Reject x86_64 Mach-O
        (app / 'Contents' / 'MacOS' / 'ais2api-client').write_bytes(make_macho(cputype=0x01000007))
        with self.assertRaisesRegex(ValueError, 'expected_MachO_ARM64'):
            checker.check_macos_bundle_dir(mnt)

        # Restore ARM64 and reject bundled server binary
        (app / 'Contents' / 'MacOS' / 'ais2api-client').write_bytes(make_macho(cputype=0x0100000C))
        (app / 'Contents' / 'MacOS' / 'ais2api').write_bytes(b'forbidden-server')
        with self.assertRaisesRegex(ValueError, 'unexpected_server_binary_in_macos_app'):
            checker.check_macos_bundle_dir(mnt)

    # --- Android .apk tests ---
    def _make_apk(self, *, pt_load_align: int = 0x4000, needed: tuple[str, ...] = ('libc.so', 'libdl.so', 'libm.so', 'liblog.so'),
                  with_debug_info: bool = False, so_mode: bytes = b'release', machine: int = 183,
                  sign: bool = True, scheme_ids: tuple[int, ...] = (0x7109871A, 0xF05368C0),
                  extra_entries: dict[str, bytes] | None = None, drop_entry: str | None = None) -> Path:
        entries: dict[str, bytes] = {
            'AndroidManifest.xml': b'\x03\x00\x08\x00manifest',
            'classes.dex': b'dex\n039\x00',
            'lib/arm64-v8a/libais2api_exec.so': make_elf(
                machine=machine,
                interpreter='/system/bin/linker64',
                needed=needed,
                pt_load_align=pt_load_align,
                with_debug_info=with_debug_info,
                mode=so_mode,
            ),
            'assets/notices/share/doc/ais2api/LICENSE': MPL_BYTES,
            'assets/notices/share/doc/ais2api/NOTICE': b'notice\n',
            'assets/notices/share/doc/ais2api/SOURCE_OFFER.md': b'https://github.com/mananekoha114/ais2api\n',
            'assets/notices/share/doc/ais2api/THIRD_PARTY_NOTICES.md': b'third party\n',
        }
        for lic in checker.REQUIRED_ANDROID_LICENSES:
            entries[f'assets/notices/share/doc/ais2api/licenses/client/{lic}'] = f'{lic} text\n'.encode('utf-8')
        if extra_entries:
            entries.update(extra_entries)
        if drop_entry:
            entries.pop(drop_entry, None)

        buf = io.BytesIO()
        with zipfile.ZipFile(buf, 'w', compression=zipfile.ZIP_STORED) as zf:
            for name, content in entries.items():
                zf.writestr(name, content)
        raw = buf.getvalue()
        if sign:
            raw = inject_apk_signing_block(raw, scheme_ids=scheme_ids)
        out = self.tmp / 'ais2api-client-0.2.0-Android-ARM64.apk'
        out.write_bytes(raw)
        write_sha256(out)
        return out

    def test_android_apk_valid_and_rejections(self):
        self._run_ok(self._make_apk())
        self._run_fail(self._make_apk(sign=False), 'missing_apk_sig_block_42')
        self._run_fail(self._make_apk(scheme_ids=(0x12345678,)), 'missing_apk_v2_or_v3_signature')
        self._run_fail(self._make_apk(pt_load_align=0x1000), 'android_so_not_16kb_aligned')
        self._run_fail(self._make_apk(needed=('libc.so', 'libc++_shared.so')), 'unexpected_android_so_dependency')
        self._run_fail(
            self._make_apk(extra_entries={'lib/arm64-v8a/libc++_shared.so': b'\x7fELF'}),
            'unexpected_libcxx_shared_in_apk',
        )
        self._run_fail(self._make_apk(with_debug_info=True), 'unstripped_elf_debug_info')
        self._run_fail(self._make_apk(so_mode=b'dev'), 'dev_build_in_release_archive')
        self._run_fail(self._make_apk(machine=62), 'unexpected_ELF_architecture')
        self._run_fail(
            self._make_apk(drop_entry='assets/notices/share/doc/ais2api/licenses/client/android/android-java-libraries-NOTICES.txt'),
            'missing_client_license:android/android-java-libraries-NOTICES.txt',
        )
        self._run_fail(
            self._make_apk(drop_entry='assets/notices/share/doc/ais2api/SOURCE_OFFER.md'),
            'missing_or_empty_doc:SOURCE_OFFER.md',
        )
        self._run_fail(
            self._make_apk(extra_entries={'assets/config.json': b'{}'}),
            'private_or_build_files_in_archive',
        )

    def test_camoufox_notice_and_path_traversal_rejections(self):
        # Missing Camoufox MPL-2.0 source notice must fail in release mode
        self._run_fail(
            self._make_linux_targz(
                'linux-x64',
                drop_license='share/doc/ais2api/licenses/camoufox/SOURCE_AND_LICENSE.txt',
            ),
            'missing_camoufox_source_notice',
        )
        # Path traversal entry in tar.gz must fail
        bad_tar = self.tmp / 'ais2api-client-0.2.0-Linux-X64-traversal.tar.gz'
        with tarfile.open(bad_tar, 'w:gz') as tar:
            info = tarfile.TarInfo('root/../escape.txt')
            info.size = 2
            tar.addfile(info, io.BytesIO(b'hi'))
        write_sha256(bad_tar)
        self._run_fail(bad_tar, 'unsafe_archive_entry')

        # Path traversal entry in APK must fail
        buf = io.BytesIO()
        with zipfile.ZipFile(buf, 'w') as zf:
            zf.writestr('../evil.txt', b'x')
        bad_apk = self.tmp / 'ais2api-client-0.2.0-Android-ARM64-traversal.apk'
        bad_apk.write_bytes(inject_apk_signing_block(buf.getvalue()))
        write_sha256(bad_apk)
        self._run_fail(bad_apk, 'unsafe_archive_entry')

    def test_build_client_metadata_and_format_parser(self):
        spec = importlib.util.spec_from_file_location('build_client', ROOT / 'scripts/build-client.py')
        builder = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(builder)
        ver = builder.read_canonical_version()
        self.assertRegex(ver, r'^[0-9]+\.[0-9]+\.[0-9]+$')
        self.assertEqual(builder.parse_formats('windows-x64', None), ['7z', 'msi'])
        self.assertEqual(builder.parse_formats('linux-x64', None), ['targz', 'deb', 'appimage'])
        self.assertEqual(builder.parse_formats('linux-arm64', 'deb,appimage'), ['deb', 'appimage'])
        self.assertEqual(builder.parse_formats('macos-arm64', None), ['dmg'])
        self.assertEqual(builder.parse_formats('android-arm64', None), ['apk'])
        with self.assertRaises(ValueError):
            builder.parse_formats('macos-arm64', 'msi')

    def test_ensure_fpgen_model_dir_local_download_and_rejections(self):
        spec = importlib.util.spec_from_file_location('build_client', ROOT / 'scripts/build-client.py')
        builder = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(builder)

        f1 = b'network-model-bytes'
        f2 = b'values-dat-bytes'
        zip_buf = io.BytesIO()
        with zipfile.ZipFile(zip_buf, 'w', compression=zipfile.ZIP_DEFLATED) as zf:
            zf.writestr('fingerprint-network.json.zst', f1)
            zf.writestr('values.dat.zst', f2)
        archive_bytes = zip_buf.getvalue()

        manifest = {
            'fpgen_model': {
                'tag': 'model-2/2026',
                'url': 'https://example.org/model-release.zip',
                'size': len(archive_bytes),
                'sha256': hashlib.sha256(archive_bytes).hexdigest(),
                'file_sha256': {
                    'fingerprint-network.json.zst': hashlib.sha256(f1).hexdigest(),
                    'values.dat.zst': hashlib.sha256(f2).hexdigest(),
                },
            }
        }

        fake_repo = self.tmp / 'repo'
        fake_repo.mkdir()
        cache_root = self.tmp / 'cache'
        downloads = {'count': 0}

        def fake_download(_url: str, dst: Path) -> None:
            downloads['count'] += 1
            dst.write_bytes(archive_bytes)

        # 1. Downloads, verifies, and extracts into cache when absent
        resolved = builder.ensure_fpgen_model_dir(
            repo_root=fake_repo, manifest=manifest, cache_root=cache_root, download_fn=fake_download
        )
        self.assertEqual(downloads['count'], 1)
        self.assertEqual(resolved, (cache_root / 'model-2-2026').resolve())
        self.assertEqual((resolved / 'values.dat.zst').read_bytes(), f2)

        # 2. Second call hits cache with zero downloads
        resolved_again = builder.ensure_fpgen_model_dir(
            repo_root=fake_repo, manifest=manifest, cache_root=cache_root, download_fn=fake_download
        )
        self.assertEqual(downloads['count'], 1)
        self.assertEqual(resolved_again, resolved)

        # 3. Local .tools/prebuilt/fpgen/<tag> takes priority with zero downloads
        prebuilt = fake_repo / '.tools' / 'prebuilt' / 'fpgen' / 'model-2-2026'
        prebuilt.mkdir(parents=True)
        (prebuilt / 'fingerprint-network.json.zst').write_bytes(f1)
        (prebuilt / 'values.dat.zst').write_bytes(f2)
        resolved_local = builder.ensure_fpgen_model_dir(
            repo_root=fake_repo, manifest=manifest, cache_root=self.tmp / 'empty_cache', download_fn=fake_download
        )
        self.assertEqual(downloads['count'], 1)
        self.assertEqual(resolved_local, prebuilt.resolve())

        # 4. Reject archive size mismatch
        bad_size_archive = self.tmp / 'bad_size.zip'
        bad_size_archive.write_bytes(archive_bytes + b'x')
        with self.assertRaisesRegex(ValueError, 'fpgen_model_archive_size_mismatch'):
            builder.extract_and_verify_fpgen_archive(bad_size_archive, self.tmp / 'out1', manifest['fpgen_model'])

        # 5. Reject archive SHA-256 mismatch
        bad_sha_archive = self.tmp / 'bad_sha.zip'
        bad_sha_archive.write_bytes(b'\x00' * len(archive_bytes))
        with self.assertRaisesRegex(ValueError, 'fpgen_model_archive_sha256_mismatch'):
            builder.extract_and_verify_fpgen_archive(bad_sha_archive, self.tmp / 'out2', manifest['fpgen_model'])

        # 6. Reject tampered inner file hash even if outer archive matches
        tampered_buf = io.BytesIO()
        with zipfile.ZipFile(tampered_buf, 'w') as zf:
            zf.writestr('fingerprint-network.json.zst', b'tampered!')
            zf.writestr('values.dat.zst', f2)
        tampered_bytes = tampered_buf.getvalue()
        tampered_manifest = dict(manifest['fpgen_model'])
        tampered_manifest['size'] = len(tampered_bytes)
        tampered_manifest['sha256'] = hashlib.sha256(tampered_bytes).hexdigest()
        tampered_archive = self.tmp / 'tampered_inner.zip'
        tampered_archive.write_bytes(tampered_bytes)
        with self.assertRaisesRegex(ValueError, 'fpgen_model_file_sha256_mismatch'):
            builder.extract_and_verify_fpgen_archive(tampered_archive, self.tmp / 'out3', tampered_manifest)

    def test_build_client_android_local_tools_discovery(self):
        spec = importlib.util.spec_from_file_location('build_client', ROOT / 'scripts/build-client.py')
        builder = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(builder)

        fake_repo = self.tmp / 'android_tools_repo'
        exe_ext = '.exe' if os.name == 'nt' else ''
        local_dotnet = fake_repo / '.tools' / 'dotnet' / f'dotnet{exe_ext}'
        local_keytool = fake_repo / '.tools' / 'jdk-21' / 'bin' / f'keytool{exe_ext}'
        local_ndk = fake_repo / '.tools' / 'android-sdk' / 'ndk' / '27.2.12479018'
        local_dotnet.parent.mkdir(parents=True)
        local_dotnet.write_bytes(b'dotnet')
        local_keytool.parent.mkdir(parents=True)
        local_keytool.write_bytes(b'keytool')
        local_ndk.mkdir(parents=True)

        saved = {k: os.environ.pop(k, None) for k in ('DOTNET_EXE', 'JAVA_HOME', 'ANDROID_HOME', 'ANDROID_SDK_ROOT', 'ANDROID_NDK_HOME', 'ANDROID_NDK_ROOT')}
        try:
            self.assertEqual(Path(builder.find_dotnet(prefer_android=True, repo_root=fake_repo)), local_dotnet)
            self.assertEqual(builder.find_java_home(repo_root=fake_repo), fake_repo / '.tools' / 'jdk-21')
            sdk = builder.find_android_sdk(repo_root=fake_repo)
            self.assertEqual(sdk, fake_repo / '.tools' / 'android-sdk')
            self.assertEqual(builder.find_android_ndk(sdk), local_ndk)
            env = builder.dotnet_env(
                str(local_dotnet),
                {'JAVA_HOME': str(fake_repo / '.tools' / 'jdk-21')},
                prepend_paths=[str(local_keytool.parent)],
            )
            self.assertEqual(env['DOTNET_ROOT'], str(local_dotnet.resolve().parent))
            self.assertEqual(env['DOTNET_MULTILEVEL_LOOKUP'], '0')
            path_parts = env['PATH'].split(os.pathsep)
            self.assertEqual(path_parts[0], str(local_dotnet.resolve().parent))
            self.assertEqual(path_parts[1], str(local_keytool.parent))
        finally:
            for k, v in saved.items():
                if v is not None:
                    os.environ[k] = v

    def test_build_client_link_or_copy(self):
        spec = importlib.util.spec_from_file_location('build_client', ROOT / 'scripts/build-client.py')
        builder = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(builder)

        src = self.tmp / 'payload.bin'
        src.write_bytes(b'hardlink-payload-bytes')

        # 1. Hardlink on the same filesystem shares the underlying file
        dst_link = self.tmp / 'linked.bin'
        ret = builder._link_or_copy(src, dst_link)
        self.assertEqual(ret, dst_link)
        self.assertEqual(dst_link.read_bytes(), b'hardlink-payload-bytes')
        self.assertTrue(os.path.samefile(src, dst_link))

        # 2. Fallback to shutil.copy2 when os.link raises OSError (e.g. EXDEV)
        dst_copy = self.tmp / 'copied.bin'
        with mock.patch.object(
            builder.os, 'link', side_effect=OSError(errno.EXDEV, 'Invalid cross-device link')
        ):
            ret_copy = builder._link_or_copy(src, dst_copy)
        self.assertEqual(ret_copy, dst_copy)
        self.assertEqual(dst_copy.read_bytes(), b'hardlink-payload-bytes')
        self.assertFalse(os.path.samefile(src, dst_copy))

        # 3. Works with shutil.copytree(copy_function=_link_or_copy)
        src_tree = self.tmp / 'tree_src'
        (src_tree / 'sub').mkdir(parents=True)
        (src_tree / 'sub' / 'file.dat').write_bytes(b'tree-bytes')
        dst_tree = self.tmp / 'tree_dst'
        shutil.copytree(src_tree, dst_tree, copy_function=builder._link_or_copy)
        self.assertTrue(os.path.samefile(src_tree / 'sub' / 'file.dat', dst_tree / 'sub' / 'file.dat'))
        shutil.rmtree(dst_tree)
        self.assertEqual((src_tree / 'sub' / 'file.dat').read_bytes(), b'tree-bytes')

    def test_build_client_require_release_signing_rejects_missing_keystore(self):
        spec = importlib.util.spec_from_file_location('build_client', ROOT / 'scripts/build-client.py')
        builder = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(builder)

        saved = {
            k: os.environ.pop(k, None)
            for k in ('ANDROID_KEYSTORE_BASE64', 'ANDROID_KEYSTORE_PATH')
        }
        try:
            with self.assertRaisesRegex(RuntimeError, '--require-release-signing'):
                builder.build_android(
                    '0.3.0', None, self.tmp / 'stage', self.tmp / 'out',
                    require_release_signing=True,
                )

            # Whitespace-only values must also be rejected via CLI entry point
            os.environ['ANDROID_KEYSTORE_BASE64'] = '   '
            os.environ['ANDROID_KEYSTORE_PATH'] = ''
            with self.assertRaisesRegex(RuntimeError, 'ANDROID_KEYSTORE_BASE64'):
                builder.main([
                    '--platform', 'android-arm64',
                    '--require-release-signing',
                    '--stage-root', str(self.tmp / 'stage'),
                    '--output-dir', str(self.tmp / 'out'),
                ])
        finally:
            for k in ('ANDROID_KEYSTORE_BASE64', 'ANDROID_KEYSTORE_PATH'):
                os.environ.pop(k, None)
                if saved[k] is not None:
                    os.environ[k] = saved[k]


if __name__ == '__main__':
    unittest.main()
