#!/usr/bin/env python3
# Copyright (c) 2026 Mana Nekoha (mananekoha114)
# SPDX-License-Identifier: MPL-2.0
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.

"""Offline end-to-end smoke test for the Avalonia desktop client and ACP v2 gateway.

Pure Python 3 standard library; cross-platform Windows and Linux.
No browser preparation or real Google credentials/requests are performed.
"""

from __future__ import annotations

import argparse
import base64
import ctypes
from enum import IntEnum
import hashlib
import hmac
import json
import os
from pathlib import Path
import secrets
import shutil
import socket
import struct
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.request


# ---------------------------------------------------------------------------
# ACP v2 Wire Constants & Codec
# ---------------------------------------------------------------------------

ACP_MAGIC = b"\xA2\x41"
ACP_VERSION = 2
ACP_HEADER_BYTES = 12
ACP_MAX_PAYLOAD_BYTES = 8 * 1024 * 1024  # 8 MiB
WS_GUID = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11"


class FrameType(IntEnum):
    HELLO = 0x01
    HELLO_ACK = 0x02
    AUTH = 0x03
    AUTH_ACK = 0x04
    RPC_REQUEST = 0x10
    RPC_RESPONSE = 0x11
    STREAM_CHUNK = 0x12
    EVENT_PUSH = 0x20
    CANCEL_STREAM = 0x30
    PING = 0xFE
    PONG = 0xFF


VALID_FRAME_TYPES = frozenset(int(ft) for ft in FrameType)


class AcpProtocolError(Exception):
    """Raised on malformed ACP v2 frames or transport errors."""


class SmokeFailure(Exception):
    """Label-only failure so secrets or raw child output are never echoed."""


def encode_frame(frame_type: int, stream_id: int, payload: bytes = b"") -> bytes:
    if int(frame_type) not in VALID_FRAME_TYPES:
        raise AcpProtocolError("invalid_frame_type")
    if stream_id < 0 or stream_id > 0xFFFFFFFF:
        raise AcpProtocolError("invalid_stream_id")
    if len(payload) > ACP_MAX_PAYLOAD_BYTES:
        raise AcpProtocolError("payload_too_large")
    header = struct.pack(
        "<2sBBII",
        ACP_MAGIC,
        ACP_VERSION,
        int(frame_type),
        stream_id,
        len(payload),
    )
    return header + payload


def encode_json_frame(frame_type: int, stream_id: int, body: dict) -> bytes:
    raw = json.dumps(body, separators=(",", ":"), ensure_ascii=False).encode("utf-8")
    return encode_frame(frame_type, stream_id, raw)


def decode_header(header: bytes) -> tuple[int, int, int]:
    if len(header) != ACP_HEADER_BYTES:
        raise AcpProtocolError("truncated_header")
    magic, version, ftype, stream_id, length = struct.unpack("<2sBBII", header)
    if magic != ACP_MAGIC:
        raise AcpProtocolError("invalid_magic")
    if version != ACP_VERSION:
        raise AcpProtocolError("unsupported_version")
    if ftype not in VALID_FRAME_TYPES:
        raise AcpProtocolError("unknown_frame_type")
    if length > ACP_MAX_PAYLOAD_BYTES:
        raise AcpProtocolError("payload_too_large")
    return ftype, stream_id, length


def compute_auth_hmac(
    admin_key: str,
    server_nonce: str,
    server_time: int,
    client_nonce: str,
) -> str:
    mac_input = f"{server_nonce}:{int(server_time)}:{client_nonce}".encode("ascii")
    return hmac.new(admin_key.encode("utf-8"), mac_input, hashlib.sha256).hexdigest()


# ---------------------------------------------------------------------------
# .ais2vault v1 Binary Format & Pure-Stdlib AES-256-GCM
# ---------------------------------------------------------------------------

VAULT_MAGIC = b"AIS2VLT\x01"
VAULT_SALT_BYTES = 16
VAULT_NONCE_BYTES = 12
VAULT_TAG_BYTES = 16
VAULT_AAD_BYTES = 40  # 8 (magic) + 4 (iterations) + 16 (salt) + 12 (nonce)
VAULT_MIN_BYTES = 56  # 40 (AAD) + 16 (GCM tag)
VAULT_MIN_ITERATIONS = 100000
VAULT_MAX_ITERATIONS = 5000000
VAULT_DEFAULT_ITERATIONS = 600000
VAULT_MIN_PASSPHRASE_BYTES = 8

# FIPS 197 AES S-Box
_AES_SBOX = (
    0x63, 0x7C, 0x77, 0x7B, 0xF2, 0x6B, 0x6F, 0xC5, 0x30, 0x01, 0x67, 0x2B, 0xFE, 0xD7, 0xAB, 0x76,
    0xCA, 0x82, 0xC9, 0x7D, 0xFA, 0x59, 0x47, 0xF0, 0xAD, 0xD4, 0xA2, 0xAF, 0x9C, 0xA4, 0x72, 0xC0,
    0xB7, 0xFD, 0x93, 0x26, 0x36, 0x3F, 0xF7, 0xCC, 0x34, 0xA5, 0xE5, 0xF1, 0x71, 0xD8, 0x31, 0x15,
    0x04, 0xC7, 0x23, 0xC3, 0x18, 0x96, 0x05, 0x9A, 0x07, 0x12, 0x80, 0xE2, 0xEB, 0x27, 0xB2, 0x75,
    0x09, 0x83, 0x2C, 0x1A, 0x1B, 0x6E, 0x5A, 0xA0, 0x52, 0x3B, 0xD6, 0xB3, 0x29, 0xE3, 0x2F, 0x84,
    0x53, 0xD1, 0x00, 0xED, 0x20, 0xFC, 0xB1, 0x5B, 0x6A, 0xCB, 0xBE, 0x39, 0x4A, 0x4C, 0x58, 0xCF,
    0xD0, 0xEF, 0xAA, 0xFB, 0x43, 0x4D, 0x33, 0x85, 0x45, 0xF9, 0x02, 0x7F, 0x50, 0x3C, 0x9F, 0xA8,
    0x51, 0xA3, 0x40, 0x8F, 0x92, 0x9D, 0x38, 0xF5, 0xBC, 0xB6, 0xDA, 0x21, 0x10, 0xFF, 0xF3, 0xD2,
    0xCD, 0x0C, 0x13, 0xEC, 0x5F, 0x97, 0x44, 0x17, 0xC4, 0xA7, 0x7E, 0x3D, 0x64, 0x5D, 0x19, 0x73,
    0x60, 0x81, 0x4F, 0xDC, 0x22, 0x2A, 0x90, 0x88, 0x46, 0xEE, 0xB8, 0x14, 0xDE, 0x5E, 0x0B, 0xDB,
    0xE0, 0x32, 0x3A, 0x0A, 0x49, 0x06, 0x24, 0x5C, 0xC2, 0xD3, 0xAC, 0x62, 0x91, 0x95, 0xE4, 0x79,
    0xE7, 0xC8, 0x37, 0x6D, 0x8D, 0xD5, 0x4E, 0xA9, 0x6C, 0x56, 0xF4, 0xEA, 0x65, 0x7A, 0xAE, 0x08,
    0xBA, 0x78, 0x25, 0x2E, 0x1C, 0xA6, 0xB4, 0xC6, 0xE8, 0xDD, 0x74, 0x1F, 0x4B, 0xBD, 0x8B, 0x8A,
    0x70, 0x3E, 0xB5, 0x66, 0x48, 0x03, 0xF6, 0x0E, 0x61, 0x35, 0x57, 0xB9, 0x86, 0xC1, 0x1D, 0x9E,
    0xE1, 0xF8, 0x98, 0x11, 0x69, 0xD9, 0x8E, 0x94, 0x9B, 0x1E, 0x87, 0xE9, 0xCE, 0x55, 0x28, 0xDF,
    0x8C, 0xA1, 0x89, 0x0D, 0xBF, 0xE6, 0x42, 0x68, 0x41, 0x99, 0x2D, 0x0F, 0xB0, 0x54, 0xBB, 0x16,
)
_AES_RCON = (0x01, 0x02, 0x04, 0x08, 0x10, 0x20, 0x40, 0x80)


def _xtime(a: int) -> int:
    return ((a << 1) ^ 0x1B) & 0xFF if (a & 0x80) else (a << 1)


def _aes256_expand_key(key: bytes) -> list[bytes]:
    if len(key) != 32:
        raise ValueError("AES-256 key must be 32 bytes")
    words = [list(key[i : i + 4]) for i in range(0, 32, 4)]
    rcon_idx = 0
    for i in range(8, 60):
        temp = list(words[i - 1])
        if i % 8 == 0:
            temp = [_AES_SBOX[temp[1]] ^ _AES_RCON[rcon_idx],
                    _AES_SBOX[temp[2]],
                    _AES_SBOX[temp[3]],
                    _AES_SBOX[temp[0]]]
            rcon_idx += 1
        elif i % 8 == 4:
            temp = [_AES_SBOX[b] for b in temp]
        prev = words[i - 8]
        words.append([prev[j] ^ temp[j] for j in range(4)])
    return [
        bytes(words[r * 4] + words[r * 4 + 1] + words[r * 4 + 2] + words[r * 4 + 3])
        for r in range(15)
    ]


def _aes256_encrypt_block(round_keys: list[bytes], block: bytes) -> bytes:
    rk0 = round_keys[0]
    s = [block[i] ^ rk0[i] for i in range(16)]
    for rnd in range(1, 14):
        s = [_AES_SBOX[b] for b in s]
        # ShiftRows (column-major layout)
        s = [
            s[0], s[5], s[10], s[15],
            s[4], s[9], s[14], s[3],
            s[8], s[13], s[2], s[7],
            s[12], s[1], s[6], s[11],
        ]
        # MixColumns
        out = [0] * 16
        for c in range(0, 16, 4):
            a0, a1, a2, a3 = s[c], s[c + 1], s[c + 2], s[c + 3]
            t = a0 ^ a1 ^ a2 ^ a3
            out[c] = a0 ^ t ^ _xtime(a0 ^ a1)
            out[c + 1] = a1 ^ t ^ _xtime(a1 ^ a2)
            out[c + 2] = a2 ^ t ^ _xtime(a2 ^ a3)
            out[c + 3] = a3 ^ t ^ _xtime(a3 ^ a0)
        rk = round_keys[rnd]
        s = [out[i] ^ rk[i] for i in range(16)]
    # Final round (no MixColumns)
    s = [_AES_SBOX[b] for b in s]
    s = [
        s[0], s[5], s[10], s[15],
        s[4], s[9], s[14], s[3],
        s[8], s[13], s[2], s[7],
        s[12], s[1], s[6], s[11],
    ]
    rk14 = round_keys[14]
    return bytes(s[i] ^ rk14[i] for i in range(16))


def _gf128_mul(x: int, y: int) -> int:
    z = 0
    v = y
    for i in range(127, -1, -1):
        if (x >> i) & 1:
            z ^= v
        if v & 1:
            v = (v >> 1) ^ 0xE1000000000000000000000000000000
        else:
            v >>= 1
    return z


def _ghash(h_int: int, aad: bytes, ciphertext: bytes) -> bytes:
    y = 0
    for data in (aad, ciphertext):
        pad_len = (-len(data)) % 16
        padded = data + (b"\x00" * pad_len)
        for off in range(0, len(padded), 16):
            blk = int.from_bytes(padded[off : off + 16], "big")
            y = _gf128_mul(y ^ blk, h_int)
    lengths = struct.pack(">QQ", len(aad) * 8, len(ciphertext) * 8)
    y = _gf128_mul(y ^ int.from_bytes(lengths, "big"), h_int)
    return y.to_bytes(16, "big")


def _inc32(counter_block: bytes) -> bytes:
    prefix = counter_block[:12]
    ctr = (struct.unpack(">I", counter_block[12:16])[0] + 1) & 0xFFFFFFFF
    return prefix + struct.pack(">I", ctr)


def _gctr(round_keys: list[bytes], icb: bytes, data: bytes) -> bytes:
    if not data:
        return b""
    cb = icb
    out = bytearray()
    for off in range(0, len(data), 16):
        ks = _aes256_encrypt_block(round_keys, cb)
        chunk = data[off : off + 16]
        out.extend(chunk[i] ^ ks[i] for i in range(len(chunk)))
        cb = _inc32(cb)
    return bytes(out)


def aes256_gcm_encrypt(key: bytes, nonce: bytes, aad: bytes, plaintext: bytes) -> tuple[bytes, bytes]:
    if len(nonce) != 12:
        raise ValueError("AES-256-GCM requires a 12-byte nonce")
    rks = _aes256_expand_key(key)
    h_int = int.from_bytes(_aes256_encrypt_block(rks, b"\x00" * 16), "big")
    j0 = nonce + b"\x00\x00\x00\x01"
    ciphertext = _gctr(rks, _inc32(j0), plaintext)
    s_block = _ghash(h_int, aad, ciphertext)
    tag = _gctr(rks, j0, s_block)
    return ciphertext, tag


def aes256_gcm_decrypt(key: bytes, nonce: bytes, aad: bytes, ciphertext: bytes, tag: bytes) -> bytes:
    if len(nonce) != 12 or len(tag) != 16:
        raise ValueError("Invalid AES-256-GCM nonce or tag length")
    rks = _aes256_expand_key(key)
    h_int = int.from_bytes(_aes256_encrypt_block(rks, b"\x00" * 16), "big")
    j0 = nonce + b"\x00\x00\x00\x01"
    expected_tag = _gctr(rks, j0, _ghash(h_int, aad, ciphertext))
    if not hmac.compare_digest(expected_tag, tag):
        raise ValueError("vault_auth_failed")
    return _gctr(rks, _inc32(j0), ciphertext)


def parse_vault_header(blob: bytes) -> dict:
    if len(blob) < VAULT_MIN_BYTES:
        raise ValueError("vault_truncated")
    if blob[:8] != VAULT_MAGIC:
        raise ValueError("vault_invalid_magic")
    iterations = struct.unpack("<I", blob[8:12])[0]
    if iterations < VAULT_MIN_ITERATIONS or iterations > VAULT_MAX_ITERATIONS:
        raise ValueError("vault_invalid_iterations")
    return {
        "magic": blob[:8],
        "iterations": iterations,
        "salt": blob[12:28],
        "nonce": blob[28:40],
        "aad": blob[:40],
        "tag": blob[40:56],
        "ciphertext": blob[56:],
    }


def vault_derive_key(passphrase: str, salt: bytes, iterations: int) -> bytes:
    pw_bytes = passphrase.encode("utf-8")
    if len(pw_bytes) < VAULT_MIN_PASSPHRASE_BYTES or len(pw_bytes) > 4096:
        raise ValueError("vault_invalid_passphrase")
    if len(salt) != VAULT_SALT_BYTES:
        raise ValueError("vault_invalid_salt")
    if iterations < VAULT_MIN_ITERATIONS or iterations > VAULT_MAX_ITERATIONS:
        raise ValueError("vault_invalid_iterations")
    return hashlib.pbkdf2_hmac("sha256", pw_bytes, salt, iterations, dklen=32)


def vault_seal_bytes(
    plaintext: bytes,
    passphrase: str,
    iterations: int = VAULT_DEFAULT_ITERATIONS,
    salt: bytes | None = None,
    nonce: bytes | None = None,
) -> bytes:
    salt_b = secrets.token_bytes(VAULT_SALT_BYTES) if salt is None else salt
    nonce_b = secrets.token_bytes(VAULT_NONCE_BYTES) if nonce is None else nonce
    if len(nonce_b) != VAULT_NONCE_BYTES:
        raise ValueError("vault_invalid_nonce")
    key = vault_derive_key(passphrase, salt_b, iterations)
    aad = VAULT_MAGIC + struct.pack("<I", iterations) + salt_b + nonce_b
    ciphertext, tag = aes256_gcm_encrypt(key, nonce_b, aad, plaintext)
    return aad + tag + ciphertext


def vault_open_bytes(blob: bytes, passphrase: str) -> bytes:
    hdr = parse_vault_header(blob)
    key = vault_derive_key(passphrase, hdr["salt"], hdr["iterations"])
    return aes256_gcm_decrypt(key, hdr["nonce"], hdr["aad"], hdr["ciphertext"], hdr["tag"])


# ---------------------------------------------------------------------------
# RFC 6455 Raw Stdlib WebSocket Framing Helpers
# ---------------------------------------------------------------------------

def ws_compute_accept(sec_key: str) -> str:
    digest = hashlib.sha1((sec_key + WS_GUID).encode("ascii")).digest()
    return base64.b64encode(digest).decode("ascii")


def ws_encode_client_frame(
    payload: bytes,
    opcode: int = 0x02,
    fin: bool = True,
    mask_key: bytes | None = None,
) -> bytes:
    if mask_key is None:
        mask_key = secrets.token_bytes(4)
    if len(mask_key) != 4:
        raise ValueError("WebSocket mask key must be 4 bytes")
    b0 = (0x80 if fin else 0x00) | (opcode & 0x0F)
    length = len(payload)
    if length < 126:
        header = bytes([b0, 0x80 | length])
    elif length <= 0xFFFF:
        header = struct.pack("!BBH", b0, 0x80 | 126, length)
    else:
        header = struct.pack("!BBQ", b0, 0x80 | 127, length)
    masked = bytes(payload[i] ^ mask_key[i & 3] for i in range(length))
    return header + mask_key + masked


def ws_decode_frame(recv_exact) -> tuple[bool, int, bytes]:
    hdr = recv_exact(2)
    fin = bool(hdr[0] & 0x80)
    opcode = hdr[0] & 0x0F
    masked = bool(hdr[1] & 0x80)
    length = hdr[1] & 0x7F
    if length == 126:
        length = struct.unpack("!H", recv_exact(2))[0]
    elif length == 127:
        length = struct.unpack("!Q", recv_exact(8))[0]
    if length > ACP_MAX_PAYLOAD_BYTES + ACP_HEADER_BYTES:
        raise AcpProtocolError("ws_frame_too_large")
    mask_key = recv_exact(4) if masked else b""
    payload = recv_exact(length) if length else b""
    if masked and payload:
        payload = bytes(payload[i] ^ mask_key[i & 3] for i in range(length))
    return fin, opcode, payload


def http_ws_upgrade_probe(host: str, port: int, path: str, timeout: float = 10.0) -> tuple[int, bytes]:
    """Send a raw RFC 6455 WebSocket upgrade request and return (status_code, body)."""
    key = base64.b64encode(secrets.token_bytes(16)).decode("ascii")
    req = (
        f"GET {path} HTTP/1.1\r\n"
        f"Host: {host}:{port}\r\n"
        f"Upgrade: websocket\r\n"
        f"Connection: Upgrade\r\n"
        f"Sec-WebSocket-Key: {key}\r\n"
        f"Sec-WebSocket-Version: 13\r\n"
        f"\r\n"
    ).encode("ascii")
    with socket.create_connection((host, port), timeout=timeout) as sock:
        sock.settimeout(timeout)
        sock.sendall(req)
        raw = bytearray()
        while b"\r\n\r\n" not in raw:
            chunk = sock.recv(4096)
            if not chunk:
                break
            raw.extend(chunk)
        sep = raw.find(b"\r\n\r\n")
        if sep < 0:
            raise AcpProtocolError("invalid_http_response")
        head_lines = raw[:sep].decode("iso-8859-1").split("\r\n")
        parts = head_lines[0].split(" ", 2)
        status = int(parts[1])
        headers: dict[str, str] = {}
        for line in head_lines[1:]:
            if ":" in line:
                k, v = line.split(":", 1)
                headers[k.strip().lower()] = v.strip()
        body = bytearray(raw[sep + 4 :])
        if "content-length" in headers:
            expected = int(headers["content-length"])
            while len(body) < expected:
                chunk = sock.recv(min(4096, expected - len(body)))
                if not chunk:
                    break
                body.extend(chunk)
            return status, bytes(body[:expected])
        return status, bytes(body)


# ---------------------------------------------------------------------------
# ACP v2 Transports (Windows Named Pipe, POSIX AF_UNIX, Raw WebSocket)
# ---------------------------------------------------------------------------

class AcpTransport:
    def send_all(self, data: bytes) -> None:
        raise NotImplementedError

    def recv_exact(self, n: int) -> bytes:
        raise NotImplementedError

    def close(self) -> None:
        raise NotImplementedError

    def __enter__(self) -> "AcpTransport":
        return self

    def __exit__(self, exc_type, exc, tb) -> None:
        self.close()


class UnixAcpTransport(AcpTransport):
    def __init__(self, endpoint: str, timeout: float = 15.0) -> None:
        if not hasattr(socket, "AF_UNIX"):
            raise AcpProtocolError("af_unix_unsupported")
        self._sock: socket.socket | None = None
        deadline = time.monotonic() + min(timeout, 10.0)
        last_err: OSError | None = None
        while True:
            sock = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
            sock.settimeout(timeout)
            try:
                sock.connect(endpoint)
                self._sock = sock
                return
            except OSError as exc:
                sock.close()
                last_err = exc
                if time.monotonic() >= deadline:
                    raise AcpProtocolError("unix_connect_failed") from last_err
                time.sleep(0.05)

    def send_all(self, data: bytes) -> None:
        if self._sock is None:
            raise AcpProtocolError("transport_closed")
        self._sock.sendall(data)

    def recv_exact(self, n: int) -> bytes:
        if self._sock is None:
            raise AcpProtocolError("transport_closed")
        buf = bytearray()
        while len(buf) < n:
            chunk = self._sock.recv(n - len(buf))
            if not chunk:
                raise AcpProtocolError("eof")
            buf.extend(chunk)
        return bytes(buf)

    def close(self) -> None:
        if self._sock is not None:
            try:
                self._sock.close()
            except OSError:
                pass
            self._sock = None


if os.name == "nt":
    _GENERIC_READ = 0x80000000
    _GENERIC_WRITE = 0x40000000
    _OPEN_EXISTING = 3
    _FILE_FLAG_OVERLAPPED = 0x40000000
    _ERROR_FILE_NOT_FOUND = 2
    _ERROR_PIPE_BUSY = 231
    _ERROR_IO_PENDING = 997
    _WAIT_OBJECT_0 = 0x00000000
    _INVALID_HANDLE_VALUE = ctypes.c_void_p(-1).value

    class _OVERLAPPED(ctypes.Structure):
        _fields_ = [
            ("Internal", ctypes.c_size_t),
            ("InternalHigh", ctypes.c_size_t),
            ("Offset", ctypes.c_uint32),
            ("OffsetHigh", ctypes.c_uint32),
            ("hEvent", ctypes.c_void_p),
        ]

    _kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
    _kernel32.CreateFileW.argtypes = [
        ctypes.c_wchar_p, ctypes.c_uint32, ctypes.c_uint32,
        ctypes.c_void_p, ctypes.c_uint32, ctypes.c_uint32, ctypes.c_void_p,
    ]
    _kernel32.CreateFileW.restype = ctypes.c_void_p
    _kernel32.WaitNamedPipeW.argtypes = [ctypes.c_wchar_p, ctypes.c_uint32]
    _kernel32.WaitNamedPipeW.restype = ctypes.c_int
    _kernel32.CreateEventW.argtypes = [
        ctypes.c_void_p, ctypes.c_int, ctypes.c_int, ctypes.c_wchar_p,
    ]
    _kernel32.CreateEventW.restype = ctypes.c_void_p
    _kernel32.ReadFile.argtypes = [
        ctypes.c_void_p, ctypes.c_void_p, ctypes.c_uint32,
        ctypes.POINTER(ctypes.c_uint32), ctypes.POINTER(_OVERLAPPED),
    ]
    _kernel32.ReadFile.restype = ctypes.c_int
    _kernel32.WriteFile.argtypes = [
        ctypes.c_void_p, ctypes.c_void_p, ctypes.c_uint32,
        ctypes.POINTER(ctypes.c_uint32), ctypes.POINTER(_OVERLAPPED),
    ]
    _kernel32.WriteFile.restype = ctypes.c_int
    _kernel32.WaitForSingleObject.argtypes = [ctypes.c_void_p, ctypes.c_uint32]
    _kernel32.WaitForSingleObject.restype = ctypes.c_uint32
    _kernel32.GetOverlappedResult.argtypes = [
        ctypes.c_void_p, ctypes.POINTER(_OVERLAPPED),
        ctypes.POINTER(ctypes.c_uint32), ctypes.c_int,
    ]
    _kernel32.GetOverlappedResult.restype = ctypes.c_int
    _kernel32.CancelIoEx.argtypes = [ctypes.c_void_p, ctypes.POINTER(_OVERLAPPED)]
    _kernel32.CancelIoEx.restype = ctypes.c_int
    _kernel32.CloseHandle.argtypes = [ctypes.c_void_p]
    _kernel32.CloseHandle.restype = ctypes.c_int


class WinNamedPipeTransport(AcpTransport):
    """Overlapped Win32 Named Pipe byte-stream client with deterministic timeouts."""

    def __init__(self, endpoint: str, timeout: float = 15.0) -> None:
        if os.name != "nt":
            raise AcpProtocolError("win_pipe_unsupported")
        self._timeout_ms = max(100, int(timeout * 1000))
        self._handle: int | None = None
        deadline = time.monotonic() + min(timeout, 10.0)
        while True:
            handle = _kernel32.CreateFileW(
                endpoint,
                _GENERIC_READ | _GENERIC_WRITE,
                0,
                None,
                _OPEN_EXISTING,
                _FILE_FLAG_OVERLAPPED,
                None,
            )
            if handle is not None and handle != _INVALID_HANDLE_VALUE:
                self._handle = handle
                return
            err = ctypes.get_last_error()
            if time.monotonic() >= deadline:
                raise AcpProtocolError(f"pipe_open_failed_{err}")
            if err == _ERROR_PIPE_BUSY:
                _kernel32.WaitNamedPipeW(endpoint, 200)
            elif err == _ERROR_FILE_NOT_FOUND:
                time.sleep(0.05)
            else:
                time.sleep(0.05)

    def _finish_overlapped(self, ov: _OVERLAPPED) -> int:
        wait_res = _kernel32.WaitForSingleObject(ov.hEvent, self._timeout_ms)
        if wait_res != _WAIT_OBJECT_0:
            _kernel32.CancelIoEx(self._handle, ctypes.byref(ov))
            transferred = ctypes.c_uint32(0)
            _kernel32.GetOverlappedResult(self._handle, ctypes.byref(ov), ctypes.byref(transferred), 1)
            raise AcpProtocolError("pipe_io_timeout")
        transferred = ctypes.c_uint32(0)
        if not _kernel32.GetOverlappedResult(self._handle, ctypes.byref(ov), ctypes.byref(transferred), 0):
            raise AcpProtocolError("pipe_io_failed")
        return int(transferred.value)

    def send_all(self, data: bytes) -> None:
        if self._handle is None:
            raise AcpProtocolError("transport_closed")
        view = memoryview(data)
        offset = 0
        while offset < len(data):
            chunk = bytes(view[offset : offset + 65536])
            ev = _kernel32.CreateEventW(None, 1, 0, None)
            if not ev:
                raise AcpProtocolError("pipe_event_failed")
            try:
                ov = _OVERLAPPED()
                ov.hEvent = ev
                written = ctypes.c_uint32(0)
                ok = _kernel32.WriteFile(
                    self._handle, chunk, len(chunk), ctypes.byref(written), ctypes.byref(ov)
                )
                if ok:
                    n = int(written.value)
                else:
                    err = ctypes.get_last_error()
                    if err != _ERROR_IO_PENDING:
                        raise AcpProtocolError(f"pipe_write_failed_{err}")
                    n = self._finish_overlapped(ov)
                if n <= 0:
                    raise AcpProtocolError("pipe_write_eof")
                offset += n
            finally:
                _kernel32.CloseHandle(ev)

    def recv_exact(self, n: int) -> bytes:
        if self._handle is None:
            raise AcpProtocolError("transport_closed")
        out = bytearray()
        while len(out) < n:
            need = min(65536, n - len(out))
            buf = ctypes.create_string_buffer(need)
            ev = _kernel32.CreateEventW(None, 1, 0, None)
            if not ev:
                raise AcpProtocolError("pipe_event_failed")
            try:
                ov = _OVERLAPPED()
                ov.hEvent = ev
                read_n = ctypes.c_uint32(0)
                ok = _kernel32.ReadFile(
                    self._handle, buf, need, ctypes.byref(read_n), ctypes.byref(ov)
                )
                if ok:
                    got = int(read_n.value)
                else:
                    err = ctypes.get_last_error()
                    if err != _ERROR_IO_PENDING:
                        raise AcpProtocolError(f"pipe_read_failed_{err}")
                    got = self._finish_overlapped(ov)
                if got <= 0:
                    raise AcpProtocolError("eof")
                out.extend(buf.raw[:got])
            finally:
                _kernel32.CloseHandle(ev)
        return bytes(out)

    def close(self) -> None:
        if self._handle is not None:
            _kernel32.CloseHandle(self._handle)
            self._handle = None


class WsAcpTransport(AcpTransport):
    """Raw stdlib RFC 6455 binary WebSocket client for /api/acp/v1."""

    def __init__(self, host: str, port: int, path: str = "/api/acp/v1", timeout: float = 15.0) -> None:
        self._sock: socket.socket | None = socket.create_connection((host, port), timeout=timeout)
        self._sock.settimeout(timeout)
        self._raw_buf = bytearray()
        self._msg_buf = bytearray()
        try:
            sec_key = base64.b64encode(secrets.token_bytes(16)).decode("ascii")
            req = (
                f"GET {path} HTTP/1.1\r\n"
                f"Host: {host}:{port}\r\n"
                f"Upgrade: websocket\r\n"
                f"Connection: Upgrade\r\n"
                f"Sec-WebSocket-Key: {sec_key}\r\n"
                f"Sec-WebSocket-Version: 13\r\n"
                f"\r\n"
            ).encode("ascii")
            self._sock.sendall(req)
            while b"\r\n\r\n" not in self._raw_buf:
                chunk = self._sock.recv(4096)
                if not chunk:
                    raise AcpProtocolError("ws_handshake_eof")
                self._raw_buf.extend(chunk)
            sep = self._raw_buf.find(b"\r\n\r\n")
            head = bytes(self._raw_buf[:sep]).decode("iso-8859-1")
            del self._raw_buf[: sep + 4]
            lines = head.split("\r\n")
            status = int(lines[0].split(" ", 2)[1])
            if status != 101:
                raise AcpProtocolError(f"ws_upgrade_status_{status}")
            headers: dict[str, str] = {}
            for line in lines[1:]:
                if ":" in line:
                    k, v = line.split(":", 1)
                    headers[k.strip().lower()] = v.strip()
            expected_accept = ws_compute_accept(sec_key)
            if headers.get("sec-websocket-accept") != expected_accept:
                raise AcpProtocolError("ws_bad_accept")
        except Exception:
            self.close()
            raise

    def _raw_recv_exact(self, n: int) -> bytes:
        if self._sock is None:
            raise AcpProtocolError("transport_closed")
        while len(self._raw_buf) < n:
            chunk = self._sock.recv(max(4096, n - len(self._raw_buf)))
            if not chunk:
                raise AcpProtocolError("eof")
            self._raw_buf.extend(chunk)
        out = bytes(self._raw_buf[:n])
        del self._raw_buf[:n]
        return out

    def send_all(self, data: bytes) -> None:
        if self._sock is None:
            raise AcpProtocolError("transport_closed")
        self._sock.sendall(ws_encode_client_frame(data, opcode=0x02))

    def _fill_message(self) -> None:
        fragments = bytearray()
        in_message = False
        while True:
            fin, opcode, payload = ws_decode_frame(self._raw_recv_exact)
            if opcode == 0x08:  # Close
                raise AcpProtocolError("ws_closed")
            if opcode == 0x09:  # Ping -> reply Pong
                if self._sock is not None:
                    self._sock.sendall(ws_encode_client_frame(payload, opcode=0x0A))
                continue
            if opcode == 0x0A:  # Pong
                continue
            if opcode == 0x02:  # Binary start
                if in_message:
                    raise AcpProtocolError("ws_nested_message")
                fragments.extend(payload)
                in_message = True
            elif opcode == 0x00:  # Continuation
                if not in_message:
                    raise AcpProtocolError("ws_unexpected_continuation")
                fragments.extend(payload)
            else:
                raise AcpProtocolError("ws_unexpected_opcode")
            if fin:
                self._msg_buf.extend(fragments)
                return

    def recv_exact(self, n: int) -> bytes:
        while len(self._msg_buf) < n:
            self._fill_message()
        out = bytes(self._msg_buf[:n])
        del self._msg_buf[:n]
        return out

    def close(self) -> None:
        if self._sock is not None:
            try:
                self._sock.sendall(ws_encode_client_frame(b"", opcode=0x08))
            except OSError:
                pass
            try:
                self._sock.close()
            except OSError:
                pass
            self._sock = None


def open_local_ipc_transport(endpoint_meta: dict, timeout: float = 15.0) -> AcpTransport:
    transport = endpoint_meta.get("transport")
    endpoint = endpoint_meta.get("endpoint")
    if not isinstance(endpoint, str) or not endpoint:
        raise AcpProtocolError("missing_endpoint")
    if transport == "pipe":
        return WinNamedPipeTransport(endpoint, timeout=timeout)
    if transport == "unix":
        return UnixAcpTransport(endpoint, timeout=timeout)
    raise AcpProtocolError("unknown_transport")


class AcpSession:
    """High-level ACP v2 client session over any AcpTransport."""

    def __init__(self, transport: AcpTransport) -> None:
        self.transport = transport
        self._next_sid = 1
        self.events: list[dict] = []

    def alloc_stream_id(self) -> int:
        sid = self._next_sid
        self._next_sid += 2
        return sid

    def send_frame(self, frame_type: int, stream_id: int, payload: bytes = b"") -> None:
        self.transport.send_all(encode_frame(frame_type, stream_id, payload))

    def send_json(self, frame_type: int, stream_id: int, body: dict) -> None:
        self.transport.send_all(encode_json_frame(frame_type, stream_id, body))

    def read_frame(self) -> tuple[int, int, bytes]:
        header = self.transport.recv_exact(ACP_HEADER_BYTES)
        ftype, sid, length = decode_header(header)
        payload = self.transport.recv_exact(length) if length else b""
        return ftype, sid, payload

    def read_next_non_event(self) -> tuple[int, int, bytes]:
        while True:
            ftype, sid, payload = self.read_frame()
            if ftype == FrameType.EVENT_PUSH:
                try:
                    self.events.append(json.loads(payload.decode("utf-8")))
                except ValueError:
                    pass
                continue
            return ftype, sid, payload

    def hello(self, client: str = "ais2api-smoke", client_version: str = "0.2.0") -> tuple[str, dict]:
        client_nonce = secrets.token_hex(32)
        self.send_json(
            FrameType.HELLO,
            0,
            {
                "version": ACP_VERSION,
                "client": client,
                "client_version": client_version,
                "client_nonce": client_nonce,
            },
        )
        ftype, sid, payload = self.read_next_non_event()
        if ftype != FrameType.HELLO_ACK or sid != 0:
            raise AcpProtocolError("expected_hello_ack")
        return client_nonce, json.loads(payload.decode("utf-8"))

    def authenticate(
        self,
        admin_key: str,
        server_nonce: str,
        server_time: int,
        client_nonce: str,
    ) -> dict:
        mac = compute_auth_hmac(admin_key, server_nonce, server_time, client_nonce)
        self.send_json(FrameType.AUTH, 0, {"hmac": mac})
        ftype, sid, payload = self.read_next_non_event()
        if ftype != FrameType.AUTH_ACK or sid != 0:
            raise AcpProtocolError("expected_auth_ack")
        return json.loads(payload.decode("utf-8"))

    def ping(self, payload: bytes = b"acp-v2-ping") -> bytes:
        self.send_frame(FrameType.PING, 0, payload)
        ftype, sid, resp = self.read_next_non_event()
        if ftype != FrameType.PONG or sid != 0:
            raise AcpProtocolError("expected_pong")
        return resp

    def rpc(self, method: str, params: dict | None = None) -> dict:
        sid = self.alloc_stream_id()
        req: dict = {"method": method}
        if params is not None:
            req["params"] = params
        self.send_json(FrameType.RPC_REQUEST, sid, req)
        while True:
            ftype, resp_sid, payload = self.read_next_non_event()
            if ftype == FrameType.RPC_RESPONSE and resp_sid == sid:
                return json.loads(payload.decode("utf-8"))

    def close(self) -> None:
        self.transport.close()

    def __enter__(self) -> "AcpSession":
        return self

    def __exit__(self, exc_type, exc, tb) -> None:
        self.close()


# ---------------------------------------------------------------------------
# Environment / Temp-Dir Helpers
# ---------------------------------------------------------------------------

def free_port() -> int:
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as listener:
        listener.bind(("127.0.0.1", 0))
        return int(listener.getsockname()[1])


def make_short_temp_dir(prefix: str = "a2s-") -> Path:
    """Create an isolated temp directory short enough for POSIX AF_UNIX sun_path < 108."""
    if os.name != "nt":
        default_tmp = Path(tempfile.gettempdir())
        candidate_sock = str(default_tmp / f"{prefix}12345678" / "a" / "d" / "acp.sock")
        if len(candidate_sock.encode("utf-8")) < 100:
            return Path(tempfile.mkdtemp(prefix=prefix, dir=default_tmp)).resolve()
        slash_tmp = Path("/tmp")
        if slash_tmp.is_dir() and os.access(slash_tmp, os.W_OK):
            return Path(tempfile.mkdtemp(prefix=prefix, dir=slash_tmp)).resolve()
    return Path(tempfile.mkdtemp(prefix=prefix)).resolve()


# ---------------------------------------------------------------------------
# Diagnostics Runtime Summary Validation
# ---------------------------------------------------------------------------

def validate_diagnostics_runtime_summary(
    diag_data: object,
    *,
    require_spidermonkey_available: bool = True,
) -> bool:
    if not isinstance(diag_data, dict):
        return False
    runtime = diag_data.get("runtime")
    if not isinstance(runtime, dict):
        return False
    if not isinstance(runtime.get("browser_configured"), bool):
        return False
    if not isinstance(runtime.get("browser_exists"), bool):
        return False
    sm = runtime.get("spidermonkey")
    if not isinstance(sm, dict):
        return False
    if not isinstance(sm.get("available"), bool) or not isinstance(sm.get("state"), str):
        return False
    if require_spidermonkey_available and sm.get("available") is not True:
        return False
    fpgen = runtime.get("fpgen_model")
    if not isinstance(fpgen, dict):
        return False
    if not isinstance(fpgen.get("source"), str) or not isinstance(fpgen.get("state"), str):
        return False
    cam = runtime.get("camoufox")
    if not isinstance(cam, dict) or not isinstance(cam.get("source"), str):
        return False
    return True


# ---------------------------------------------------------------------------
# Offline Self-Test (--selftest)
# ---------------------------------------------------------------------------

def run_selftest() -> list[str]:
    checks: list[str] = []

    def assert_check(name: str, cond: bool) -> None:
        if not cond:
            raise SmokeFailure(f"selftest_{name}")
        checks.append(name)

    # 1. ACP v2 12-byte LE frame encode/decode
    hello_bytes = encode_json_frame(FrameType.HELLO, 0, {"version": 2, "client": "selftest"})
    assert_check(
        "acp_header_magic_and_version",
        hello_bytes[:4] == b"\xA2\x41\x02\x01" and len(hello_bytes) > ACP_HEADER_BYTES,
    )
    ftype, sid, plen = decode_header(hello_bytes[:ACP_HEADER_BYTES])
    assert_check(
        "acp_header_roundtrip",
        ftype == FrameType.HELLO and sid == 0 and plen == len(hello_bytes) - ACP_HEADER_BYTES,
    )

    rpc_bytes = encode_json_frame(FrameType.RPC_REQUEST, 507, {"method": "domain.status", "params": {}})
    ftype, sid, plen = decode_header(rpc_bytes[:ACP_HEADER_BYTES])
    assert_check(
        "acp_rpc_stream_id_le",
        ftype == FrameType.RPC_REQUEST
        and sid == 507
        and rpc_bytes[4:8] == struct.pack("<I", 507)
        and plen == len(rpc_bytes) - ACP_HEADER_BYTES,
    )

    # Reject bad magic, bad version, oversized payload
    bad_hdr_rejected = True
    for bad in (
        b"\x00\x41\x02\x01" + b"\x00" * 8,
        b"\xA2\x41\x01\x01" + b"\x00" * 8,
        b"\xA2\x41\x02\x99" + b"\x00" * 8,
        struct.pack("<2sBBII", ACP_MAGIC, ACP_VERSION, FrameType.RPC_REQUEST, 1, ACP_MAX_PAYLOAD_BYTES + 1),
    ):
        try:
            decode_header(bad)
            bad_hdr_rejected = False
        except AcpProtocolError:
            pass
    assert_check("acp_header_rejects_invalid", bad_hdr_rejected)

    # 2. HMAC-SHA256 challenge-response vector
    expected_mac = hmac.new(
        b"synthetic-key-123",
        b"server_nonce_hex:1764345600:client_nonce_hex",
        hashlib.sha256,
    ).hexdigest()
    got_mac = compute_auth_hmac("synthetic-key-123", "server_nonce_hex", 1764345600, "client_nonce_hex")
    assert_check("acp_hmac_sha256_vector", got_mac == expected_mac and len(got_mac) == 64)

    # 3. NIST SP 800-38D AES-256-GCM official test vector (Test Case 16)
    nist_key = bytes.fromhex("feffe9928665731c6d6a8f9467308308feffe9928665731c6d6a8f9467308308")
    nist_iv = bytes.fromhex("cafebabefacedbaddecaf888")
    nist_pt = bytes.fromhex(
        "d9313225f88406e5a55909c5aff5269a"
        "86a7a9531534f7da2e4c303d8a318a72"
        "1c3c0c95956809532fcf0e2449a6b525"
        "b16aedf5aa0de657ba637b39"
    )
    nist_aad = bytes.fromhex("feedfacedeadbeeffeedfacedeadbeefabaddad2")
    nist_ct_expected = bytes.fromhex(
        "522dc1f099567d07f47f37a32a84427d"
        "643a8cdcbfe5c0c97598a2bd2555d1aa"
        "8cb08e48590dbb3da7b08b1056828838"
        "c5f61e6393ba7a0abcc9f662"
    )
    nist_tag_expected = bytes.fromhex("76fc6ece0f4e1768cddf8853bb2d551b")
    nist_ct, nist_tag = aes256_gcm_encrypt(nist_key, nist_iv, nist_aad, nist_pt)
    assert_check(
        "aes256_gcm_nist_vector",
        nist_ct == nist_ct_expected
        and nist_tag == nist_tag_expected
        and aes256_gcm_decrypt(nist_key, nist_iv, nist_aad, nist_ct, nist_tag) == nist_pt,
    )

    # 4. .ais2vault v1 deterministic crypto round-trip & tamper detection
    salt = bytes(range(0x00, 0x10))
    nonce = bytes(range(0x10, 0x1C))
    pt = b'{"version":1,"accounts":[]}'
    sealed = vault_seal_bytes(pt, "correct-horse-battery", 100000, salt=salt, nonce=nonce)
    hdr = parse_vault_header(sealed)
    assert_check(
        "vault_v1_header_layout",
        len(sealed) == VAULT_MIN_BYTES + len(pt)
        and sealed[:8] == VAULT_MAGIC
        and sealed[8:12] == b"\xA0\x86\x01\x00"
        and hdr["iterations"] == 100000
        and hdr["salt"] == salt
        and hdr["nonce"] == nonce,
    )
    assert_check("vault_v1_open_roundtrip", vault_open_bytes(sealed, "correct-horse-battery") == pt)

    tamper_rejected = True
    try:
        vault_open_bytes(sealed, "wrong-passphrase-123")
        tamper_rejected = False
    except ValueError:
        pass
    tampered_aad = bytearray(sealed)
    tampered_aad[12] ^= 0x01
    try:
        vault_open_bytes(bytes(tampered_aad), "correct-horse-battery")
        tamper_rejected = False
    except ValueError:
        pass
    tampered_ct = bytearray(sealed)
    tampered_ct[-1] ^= 0xFF
    try:
        vault_open_bytes(bytes(tampered_ct), "correct-horse-battery")
        tamper_rejected = False
    except ValueError:
        pass
    assert_check("vault_v1_tamper_and_passphrase_rejected", tamper_rejected)

    # 5. RFC 6455 WebSocket accept & client frame encode/decode
    assert_check(
        "ws_rfc6455_accept_vector",
        ws_compute_accept("dGhlIHNhbXBsZSBub25jZQ==") == "s3pPLMBiTxaQ9kYGzzhZRbK+xOo=",
    )
    sample_ws_payload = b"hello-acp-v2" * 20  # 240 bytes -> 16-bit extended length
    encoded_ws = ws_encode_client_frame(sample_ws_payload, opcode=0x02, mask_key=b"\x11\x22\x33\x44")
    pos = [0]

    def _mem_recv(n: int) -> bytes:
        chunk = encoded_ws[pos[0] : pos[0] + n]
        pos[0] += n
        return chunk

    fin, opcode, decoded_ws = ws_decode_frame(_mem_recv)
    assert_check(
        "ws_frame_encode_decode",
        fin is True and opcode == 0x02 and decoded_ws == sample_ws_payload and pos[0] == len(encoded_ws),
    )

    # 6. Mock domain.diagnostics.summary runtime payload round-trip & schema check
    mock_diag_resp = {
        "ok": True,
        "data": {
            "version": "0.2.0",
            "build_mode": "release",
            "runtime": {
                "build_mode": "release",
                "browser_configured": True,
                "browser_exists": True,
                "backends_needed": [],
                "fpgen_model": {
                    "tag": "model-2/2026",
                    "source": "embedded",
                    "state": "installed",
                },
                "camoufox": {
                    "source": "bundle",
                    "pinned": "158.0.1-beta.41",
                    "state": "installed",
                    "setup_needed": False,
                },
                "spidermonkey": {
                    "available": True,
                    "state": "ready",
                    "setup_needed": False,
                },
            },
        },
    }
    diag_frame = encode_json_frame(FrameType.RPC_RESPONSE, 3, mock_diag_resp)
    d_ftype, d_sid, d_plen = decode_header(diag_frame[:ACP_HEADER_BYTES])
    decoded_diag = json.loads(diag_frame[ACP_HEADER_BYTES : ACP_HEADER_BYTES + d_plen].decode("utf-8"))
    assert_check(
        "acp_diagnostics_runtime_schema",
        d_ftype == FrameType.RPC_RESPONSE
        and d_sid == 3
        and decoded_diag.get("ok") is True
        and validate_diagnostics_runtime_summary(
            decoded_diag.get("data"),
            require_spidermonkey_available=True,
        ),
    )

    return checks


# ---------------------------------------------------------------------------
# End-to-End Offline Desktop Client + Gateway A/B Smoke Harness
# ---------------------------------------------------------------------------

class GatewayInstance:
    def __init__(self, name: str, root: Path, port: int) -> None:
        self.name = name
        self.directory = root / name
        self.directory.mkdir(parents=True, exist_ok=True)
        self.config = self.directory / "config.json"
        self.data_dir = self.directory / "d"
        self.log_file = self.directory / f"serve-{name}.log"
        self.port = port
        self.process: subprocess.Popen | None = None
        self._log_handle = None

    def close_log(self) -> None:
        if self._log_handle is not None:
            try:
                self._log_handle.close()
            except OSError:
                pass
            self._log_handle = None


class ClientDesktopSmoke:
    def __init__(self, client_exe: Path, server_exe: Path, timeout: float = 30.0) -> None:
        self.current = "initialize"
        self.checks: list[str] = []
        self.timeout = timeout
        self.client_exe = client_exe.resolve(strict=True)
        self.server_exe = server_exe.resolve(strict=True)
        self.root = make_short_temp_dir("a2s-")
        self.environment = {
            k: v for k, v in os.environ.items() if not k.upper().startswith("AIS2API_")
        }
        # Isolate user profile directories so neither client nor server touches real home dirs.
        fake_home = self.root / "h"
        for var in (
            "HOME",
            "LOCALAPPDATA",
            "APPDATA",
            "USERPROFILE",
            "XDG_CONFIG_HOME",
            "XDG_DATA_HOME",
            "XDG_CACHE_HOME",
        ):
            sub = fake_home / var.lower()
            sub.mkdir(parents=True, exist_ok=True)
            self.environment[var] = str(sub)
        # Ensure headless client execution does not try to connect to a host display server.
        self.environment.pop("DISPLAY", None)
        self.environment.pop("WAYLAND_DISPLAY", None)

        self.cookie_canary = "synthetic-sapisid-canary-" + secrets.token_hex(8)
        self.strong_admin_key = "synthetic-admin-key-2026-" + secrets.token_hex(8)
        self.vault_passphrase = "synthetic-vault-passphrase-" + secrets.token_hex(6)
        self.secrets = [self.cookie_canary, self.strong_admin_key, self.vault_passphrase]

        self.opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
        self.owned_processes: list[subprocess.Popen] = []
        self.gateways: list[GatewayInstance] = []

    def check(self, label: str, condition: bool) -> None:
        self.current = label
        if not condition:
            raise SmokeFailure(label)
        self.checks.append(label)

    def no_leak(self, text: str) -> None:
        if any(secret and secret in text for secret in self.secrets):
            raise SmokeFailure("secret_redaction")

    def _run_cmd(
        self,
        argv: list[str],
        *,
        cwd: Path,
        timeout: float | None = None,
    ) -> tuple[int, str, str]:
        proc = subprocess.Popen(
            argv,
            stdin=subprocess.DEVNULL,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
            encoding="utf-8",
            errors="replace",
            cwd=cwd,
            env=self.environment,
        )
        self.owned_processes.append(proc)
        try:
            stdout, stderr = proc.communicate(timeout=timeout or self.timeout)
        except subprocess.TimeoutExpired:
            self._terminate_owned_process(proc)
            raise SmokeFailure(self.current + "_timeout") from None
        self.no_leak(stdout)
        self.no_leak(stderr)
        return proc.returncode, stdout, stderr

    def _terminate_owned_process(self, proc: subprocess.Popen) -> None:
        if proc.poll() is not None:
            return
        try:
            proc.terminate()
            proc.wait(timeout=5)
            return
        except (OSError, subprocess.TimeoutExpired):
            pass
        try:
            if os.name == "nt":
                subprocess.run(
                    ["taskkill", "/PID", str(proc.pid), "/T", "/F"],
                    stdin=subprocess.DEVNULL,
                    capture_output=True,
                    timeout=10,
                )
            else:
                proc.kill()
            proc.wait(timeout=5)
        except (OSError, subprocess.TimeoutExpired):
            pass

    def _http_raw(
        self,
        port: int,
        path: str,
        *,
        token: str | None = None,
    ) -> tuple[int, bytes]:
        headers = {"Authorization": f"Bearer {token}"} if token else {}
        req = urllib.request.Request(f"http://127.0.0.1:{port}{path}", headers=headers)
        try:
            with self.opener.open(req, timeout=10) as resp:
                status, body = resp.status, resp.read(65536)
        except urllib.error.HTTPError as err:
            status, body = err.code, err.read(65536)
        text = body.decode("utf-8", errors="replace")
        self.no_leak(text)
        return status, body

    def _spawn_gateway(self, name: str) -> tuple[GatewayInstance, dict]:
        port = free_port()
        gw = GatewayInstance(name, self.root, port)
        self.gateways.append(gw)

        self.current = f"gateway_{name}_init"
        rc, stdout, _ = self._run_cmd(
            [
                str(self.server_exe),
                "--config", str(gw.config),
                "--data-dir", str(gw.data_dir),
                "init",
            ],
            cwd=gw.directory,
        )
        init_json = json.loads(stdout) if rc == 0 else {}
        self.check(
            f"gateway_{name}_init",
            rc == 0 and isinstance(init_json, dict) and gw.config.is_file(),
        )

        cfg = json.loads(gw.config.read_text(encoding="utf-8"))
        cfg.update(
            {
                "bind": "127.0.0.1",
                "port": port,
                "data_dir": str(gw.data_dir),
                "default_account_backend": "camoufox",
                "browser_executable": str(gw.directory / "browser-must-not-run"),
                "proxy": "http://127.0.0.1:9",
            }
        )
        gw.config.write_text(json.dumps(cfg, indent=2), encoding="utf-8")

        self.current = f"gateway_{name}_spawn"
        gw._log_handle = open(gw.log_file, "wb")
        proc = subprocess.Popen(
            [
                str(self.server_exe),
                "--config", str(gw.config),
                "--data-dir", str(gw.data_dir),
                "serve",
            ],
            stdin=subprocess.DEVNULL,
            stdout=gw._log_handle,
            stderr=subprocess.STDOUT,
            cwd=gw.directory,
            env=self.environment,
        )
        gw.process = proc
        self.owned_processes.append(proc)

        endpoint_file = gw.data_dir / "acp.endpoint.json"
        deadline = time.monotonic() + self.timeout
        endpoint_meta: dict | None = None
        health_ok = False
        while time.monotonic() < deadline:
            if proc.poll() is not None:
                raise SmokeFailure(f"gateway_{name}_exited_early")
            if not health_ok:
                try:
                    code, body = self._http_raw(port, "/health")
                    if code == 200 and json.loads(body.decode("utf-8")).get("status") == "alive":
                        health_ok = True
                except Exception:
                    pass
            if health_ok and endpoint_file.is_file():
                try:
                    parsed = json.loads(endpoint_file.read_text(encoding="utf-8"))
                    if isinstance(parsed, dict) and parsed.get("version") == 2 and parsed.get("endpoint"):
                        endpoint_meta = parsed
                        break
                except (OSError, ValueError):
                    pass
            time.sleep(0.05)

        self.check(
            f"gateway_{name}_ready_and_endpoint",
            health_ok
            and endpoint_meta is not None
            and endpoint_meta.get("transport") in ("pipe", "unix")
            and endpoint_meta.get("pid") == proc.pid,
        )
        assert endpoint_meta is not None
        if endpoint_meta["transport"] == "unix":
            self.check(
                f"gateway_{name}_unix_sun_path_short",
                len(endpoint_meta["endpoint"].encode("utf-8")) < 108,
            )
        return gw, endpoint_meta

    def _stop_gateway_via_ipc(self, gw: GatewayInstance, endpoint_meta: dict) -> None:
        self.current = f"gateway_{gw.name}_service_stop"
        with AcpSession(open_local_ipc_transport(endpoint_meta, timeout=15.0)) as ipc:
            ipc.hello()
            stop_res = ipc.rpc("service.stop")
            self.check(
                f"gateway_{gw.name}_service_stop_rpc",
                stop_res.get("ok") is True and stop_res.get("data", {}).get("status") == "stopping",
            )
        assert gw.process is not None
        try:
            exit_code = gw.process.wait(timeout=self.timeout)
        except subprocess.TimeoutExpired:
            raise SmokeFailure(f"gateway_{gw.name}_stop_timeout") from None
        gw.close_log()
        self.check(f"gateway_{gw.name}_clean_exit", exit_code == 0)
        if gw.log_file.is_file():
            self.no_leak(gw.log_file.read_text(encoding="utf-8", errors="replace"))

    def run(self) -> None:
        # 1. Client --headless-smoke
        self.current = "client_headless_smoke"
        rc, stdout, _ = self._run_cmd(
            [str(self.client_exe), "--headless-smoke"],
            cwd=self.root,
        )
        headless_json = None
        if rc == 0:
            try:
                headless_json = json.loads(stdout.strip())
            except ValueError:
                headless_json = None
        self.check(
            "client_headless_smoke",
            rc == 0
            and isinstance(headless_json, dict)
            and (headless_json.get("status") == "ok" or headless_json.get("ok") is True),
        )

        # 2. Spawn Gateway A
        gw_a, meta_a = self._spawn_gateway("a")

        # 3. Local ACP v2 IPC handshake, Ping/Pong, domain.status, domain.version
        with AcpSession(open_local_ipc_transport(meta_a, timeout=15.0)) as ipc_a:
            self.current = "ipc_hello"
            _, hello_ack = ipc_a.hello()
            self.check(
                "ipc_hello_ack",
                hello_ack.get("version") == 2
                and hello_ack.get("transport") == "ipc"
                and hello_ack.get("auth_required") is False
                and hello_ack.get("authenticated") is True
                and hello_ack.get("local_owner") is True
                and "zero_http_admin" in (hello_ack.get("capabilities") or []),
            )

            self.current = "ipc_ping_pong"
            pong = ipc_a.ping(b"smoke-ping-v2")
            self.check("ipc_ping_pong", pong == b"smoke-ping-v2")

            self.current = "ipc_domain_status"
            status_res = ipc_a.rpc("domain.status")
            self.check(
                "ipc_domain_status",
                status_res.get("ok") is True and status_res.get("data", {}).get("running") is True,
            )

            self.current = "ipc_domain_version"
            ver_res = ipc_a.rpc("domain.version")
            self.check(
                "ipc_domain_version",
                ver_res.get("ok") is True
                and ver_res.get("data", {}).get("acp_version") == 2
                and isinstance(ver_res.get("data", {}).get("version"), str)
                and bool(ver_res["data"]["version"]),
            )

            self.current = "ipc_domain_diagnostics_runtime"
            diag_res = ipc_a.rpc("domain.diagnostics.summary")
            self.check(
                "ipc_domain_diagnostics_runtime",
                diag_res.get("ok") is True
                and validate_diagnostics_runtime_summary(
                    diag_res.get("data"),
                    require_spidermonkey_available=True,
                ),
            )

            # 4a. Zero-HTTP Admin Mode (admin_http_enabled = false over local IPC)
            self.current = "zero_http_admin_patch"
            disable_res = ipc_a.rpc(
                "domain.config.patch",
                {"patch": {"admin_http_enabled": False}},
            )
            self.check(
                "zero_http_admin_disable_ipc",
                disable_res.get("ok") is True
                and disable_res.get("data", {}).get("applied") is True
                and disable_res.get("data", {}).get("restart_required") is False,
            )

            code_root, _ = self._http_raw(gw_a.port, "/")
            self.check("zero_http_admin_root_404", code_root == 404)

            code_adm, body_adm = self._http_raw(gw_a.port, "/api/admin/v1/status", token="admin")
            adm_err = json.loads(body_adm.decode("utf-8")) if body_adm else {}
            adm_err_obj = adm_err.get("error", {}) if isinstance(adm_err, dict) else {}
            self.check(
                "zero_http_admin_rest_403",
                code_adm == 403
                and (adm_err_obj.get("reason") or adm_err_obj.get("code")) == "admin_http_disabled",
            )

            ws_code, ws_body = http_ws_upgrade_probe("127.0.0.1", gw_a.port, "/api/acp/v1")
            self.no_leak(ws_body.decode("utf-8", errors="replace"))
            self.check("zero_http_admin_ws_403", ws_code == 403)

            ipc_still_ok = ipc_a.rpc("domain.status")
            self.check(
                "zero_http_admin_ipc_still_works",
                ipc_still_ok.get("ok") is True and ipc_still_ok.get("data", {}).get("running") is True,
            )

            # 4b. Re-enable admin_http_enabled + strong admin_key, test remote WS Auth & 409 lockout guard
            self.current = "remote_ws_enable_and_key"
            reenable_res = ipc_a.rpc(
                "domain.config.patch",
                {"patch": {"admin_http_enabled": True, "admin_key": self.strong_admin_key}},
            )
            self.check(
                "remote_ws_reenable_ipc",
                reenable_res.get("ok") is True and reenable_res.get("data", {}).get("applied") is True,
            )

            with AcpSession(WsAcpTransport("127.0.0.1", gw_a.port, "/api/acp/v1", timeout=15.0)) as ws_a:
                self.current = "remote_ws_hello"
                client_nonce, ws_hello = ws_a.hello()
                server_nonce = ws_hello.get("server_nonce")
                server_time = ws_hello.get("server_time")
                self.check(
                    "remote_ws_hello_ack",
                    ws_hello.get("transport") == "ws"
                    and ws_hello.get("auth_required") is True
                    and ws_hello.get("authenticated") is False
                    and ws_hello.get("local_owner") is False
                    and isinstance(server_nonce, str) and len(server_nonce) == 64
                    and isinstance(server_time, int),
                )

                self.current = "remote_ws_auth"
                auth_ack = ws_a.authenticate(
                    self.strong_admin_key, server_nonce, server_time, client_nonce
                )
                self.check(
                    "remote_ws_auth_ack",
                    auth_ack.get("ok") is True
                    and auth_ack.get("authenticated") is True
                    and auth_ack.get("password_change_required") is False,
                )

                self.current = "remote_ws_lockout_guard"
                lockout = ws_a.rpc(
                    "domain.config.patch",
                    {"patch": {"admin_http_enabled": False}},
                )
                self.check(
                    "remote_ws_lockout_409",
                    lockout.get("ok") is False
                    and lockout.get("error", {}).get("status") == 409
                    and lockout.get("error", {}).get("code") == "remote_admin_lockout",
                )

            # 5. .ais2vault v1 Cross-Instance Encrypted Account Sync (Gateway A -> Gateway B)
            self.current = "vault_account_import_a"
            synthetic_account_input = {
                "name": "Synthetic Vault Account",
                "email": "vault-smoke@example.com",
                "cookies": [
                    {
                        "name": "SAPISID",
                        "value": self.cookie_canary,
                        "domain": ".google.com",
                        "path": "/",
                        "secure": True,
                        "httpOnly": True,
                    },
                    {
                        "name": "SID",
                        "value": "synthetic-sid-only",
                        "domain": ".google.com",
                        "path": "/",
                        "secure": True,
                    },
                ],
            }
            imp_a = ipc_a.rpc(
                "domain.accounts.import",
                {"input": synthetic_account_input, "name": "Synthetic Vault Account"},
            )
            self.no_leak(json.dumps(imp_a))
            accounts_a = imp_a.get("data", {}).get("accounts") or []
            self.check(
                "vault_import_synthetic_account_a",
                imp_a.get("ok") is True and imp_a.get("data", {}).get("imported") == 1 and len(accounts_a) == 1,
            )
            account_id = accounts_a[0]["id"]

            self.current = "vault_fingerprint_update_a"
            fp_upd = ipc_a.rpc(
                "domain.accounts.fingerprint.update",
                {"id": account_id, "timezone": "Asia/Tokyo", "backend": "camoufox"},
            )
            fp_a = fp_upd.get("data", {})
            self.check(
                "vault_fingerprint_update_a",
                fp_upd.get("ok") is True
                and isinstance(fp_a.get("seed"), int)
                and fp_a.get("timezone") == "Asia/Tokyo"
                and fp_a.get("backend") == "camoufox",
            )
            expected_seed = fp_a["seed"]

            # 5a. vault.export (inline: true)
            self.current = "vault_export_inline"
            exp_inline = ipc_a.rpc(
                "vault.export",
                {
                    "passphrase": self.vault_passphrase,
                    "iterations": 100000,
                    "inline": True,
                },
            )
            inline_data = exp_inline.get("data", {})
            inline_b64 = inline_data.get("vault_base64", "")
            inline_bytes = base64.b64decode(inline_b64) if isinstance(inline_b64, str) and inline_b64 else b""
            inline_hdr = parse_vault_header(inline_bytes) if len(inline_bytes) >= VAULT_MIN_BYTES else {}
            self.check(
                "vault_export_inline",
                exp_inline.get("ok") is True
                and inline_data.get("accounts_exported") == 1
                and inline_data.get("total_bytes") == len(inline_bytes)
                and inline_data.get("sha256") == hashlib.sha256(inline_bytes).hexdigest()
                and inline_hdr.get("iterations") == 100000,
            )

            # 5b. vault.export (inline: false -> StreamChunk binary chunks + terminal RpcResponse)
            self.current = "vault_export_stream"
            stream_sid = ipc_a.alloc_stream_id()
            ipc_a.send_json(
                FrameType.RPC_REQUEST,
                stream_sid,
                {
                    "method": "vault.export",
                    "params": {
                        "passphrase": self.vault_passphrase,
                        "iterations": 100000,
                        "inline": False,
                    },
                },
            )
            streamed_vault = bytearray()
            chunk_count = 0
            stream_summary: dict | None = None
            while True:
                ftype, resp_sid, payload = ipc_a.read_next_non_event()
                if ftype == FrameType.STREAM_CHUNK and resp_sid == stream_sid:
                    streamed_vault.extend(payload)
                    chunk_count += 1
                    continue
                if ftype == FrameType.RPC_RESPONSE and resp_sid == stream_sid:
                    stream_summary = json.loads(payload.decode("utf-8"))
                    break
            stream_bytes = bytes(streamed_vault)
            stream_data = (stream_summary or {}).get("data", {})
            stream_hdr = parse_vault_header(stream_bytes) if len(stream_bytes) >= VAULT_MIN_BYTES else {}
            self.check(
                "vault_export_stream_chunks",
                stream_summary is not None
                and stream_summary.get("ok") is True
                and chunk_count >= 1
                and stream_data.get("accounts_exported") == 1
                and stream_data.get("total_bytes") == len(stream_bytes)
                and stream_data.get("sha256") == hashlib.sha256(stream_bytes).hexdigest()
                and stream_hdr.get("iterations") == 100000,
            )

            # 5c. Spawn isolated Gateway B and import streamed .ais2vault
            gw_b, meta_b = self._spawn_gateway("b")
            with AcpSession(open_local_ipc_transport(meta_b, timeout=15.0)) as ipc_b:
                ipc_b.hello()
                self.current = "vault_import_gateway_b"
                imp_b = ipc_b.rpc(
                    "vault.import",
                    {
                        "passphrase": self.vault_passphrase,
                        "vault_base64": base64.b64encode(stream_bytes).decode("ascii"),
                    },
                )
                self.no_leak(json.dumps(imp_b))
                self.check(
                    "vault_import_gateway_b",
                    imp_b.get("ok") is True and imp_b.get("data", {}).get("imported") == 1,
                )

                self.current = "vault_verify_gateway_b_account"
                list_b = ipc_b.rpc("domain.accounts.list")
                self.no_leak(json.dumps(list_b))
                b_accounts = list_b.get("data", {}).get("accounts") or []
                self.check(
                    "vault_gateway_b_account_id_matches",
                    list_b.get("ok") is True
                    and len(b_accounts) == 1
                    and b_accounts[0].get("id") == account_id,
                )

                fp_b_res = ipc_b.rpc("domain.accounts.fingerprint", {"id": account_id})
                fp_b = fp_b_res.get("data", {})
                self.check(
                    "vault_gateway_b_fingerprint_matches",
                    fp_b_res.get("ok") is True
                    and fp_b.get("seed") == expected_seed
                    and fp_b.get("timezone") == "Asia/Tokyo"
                    and fp_b.get("backend") == "camoufox",
                )

            # 6. logs.tail (StreamChunk + CancelStream -> terminal RpcResponse),
            #    queue.snapshot, queue.drain, browser.recycle
            self.current = "logs_tail_stream"
            tail_sid = ipc_a.alloc_stream_id()
            ipc_a.send_json(
                FrameType.RPC_REQUEST,
                tail_sid,
                {"method": "logs.tail", "params": {"cursor": "0", "limit": 50}},
            )
            got_log_chunk = False
            for _ in range(30):
                ftype, resp_sid, payload = ipc_a.read_next_non_event()
                if ftype == FrameType.STREAM_CHUNK and resp_sid == tail_sid:
                    chunk_obj = json.loads(payload.decode("utf-8"))
                    if isinstance(chunk_obj, dict) and "next_cursor" in chunk_obj:
                        got_log_chunk = True
                        break
            self.check("logs_tail_stream_chunk", got_log_chunk)

            self.current = "logs_tail_cancel"
            ipc_a.send_frame(FrameType.CANCEL_STREAM, tail_sid, b"{}")
            tail_cancelled = False
            for _ in range(30):
                ftype, resp_sid, payload = ipc_a.read_next_non_event()
                if ftype == FrameType.RPC_RESPONSE and resp_sid == tail_sid:
                    resp_obj = json.loads(payload.decode("utf-8"))
                    if resp_obj.get("ok") is True and resp_obj.get("data", {}).get("cancelled") is True:
                        tail_cancelled = True
                    break
            self.check("logs_tail_cancel_response", tail_cancelled)

            self.current = "queue_snapshot"
            q_snap = ipc_a.rpc("queue.snapshot")
            self.check(
                "queue_snapshot",
                q_snap.get("ok") is True
                and "active" in q_snap.get("data", {})
                and isinstance(q_snap.get("data", {}).get("queued"), list),
            )

            self.current = "queue_drain"
            q_drain = ipc_a.rpc("queue.drain", {"include_active": False})
            self.check(
                "queue_drain",
                q_drain.get("ok") is True
                and isinstance(q_drain.get("data", {}).get("cancelled_queued"), int)
                and isinstance(q_drain.get("data", {}).get("cancelled_active"), bool),
            )

            self.current = "browser_recycle"
            recycle = ipc_a.rpc("browser.recycle", {"force": False})
            self.check(
                "browser_recycle",
                recycle.get("ok") is True
                and isinstance(recycle.get("data", {}).get("busy"), bool)
                and isinstance(recycle.get("data", {}).get("recycled"), bool),
            )

        # Clean service.stop on both Gateway B and Gateway A
        self._stop_gateway_via_ipc(gw_b, meta_b)
        self._stop_gateway_via_ipc(gw_a, meta_a)

    def cleanup(self) -> bool:
        all_exited = True
        for proc in self.owned_processes:
            self._terminate_owned_process(proc)
            if proc.poll() is None:
                all_exited = False
        for gw in self.gateways:
            gw.close_log()
        try:
            if self.root.exists():
                if self.root.is_symlink() or not self.root.name.startswith("a2s-"):
                    return False
                shutil.rmtree(self.root)
            return all_exited and not self.root.exists()
        except Exception:
            return False


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--client",
        type=Path,
        default=None,
        help="path to ais2api-client executable",
    )
    parser.add_argument(
        "--server",
        type=Path,
        default=None,
        help="path to ais2api gateway executable",
    )
    parser.add_argument(
        "--selftest",
        action="store_true",
        help="run offline ACP v2 frame/crypto/WebSocket helper self-tests without binaries",
    )
    parser.add_argument(
        "--timeout",
        type=float,
        default=30.0,
        help="per-step timeout in seconds (default: 30)",
    )
    args = parser.parse_args(argv)

    if not args.selftest and (args.client is None or args.server is None):
        parser.error("provide --selftest, or both --client and --server")
    if (args.client is None) != (args.server is None):
        parser.error("--client and --server must be provided together")

    checks: list[str] = []
    failure: str | None = None
    smoke: ClientDesktopSmoke | None = None
    clean = True

    try:
        if args.selftest:
            checks.extend(run_selftest())
        if args.client is not None and args.server is not None:
            smoke = ClientDesktopSmoke(args.client, args.server, timeout=args.timeout)
            smoke.run()
            checks.extend(smoke.checks)
    except SmokeFailure as exc:
        if smoke is not None:
            checks.extend(smoke.checks)
        failure = str(exc) or (smoke.current if smoke is not None else "unknown")
    except Exception:
        if smoke is not None:
            checks.extend(smoke.checks)
            failure = smoke.current
        else:
            failure = "selftest_exception"
    finally:
        if smoke is not None:
            clean = smoke.cleanup()

    if not clean:
        failure = failure or "cleanup_not_confirmed"

    report: dict = {
        "ok": failure is None,
        "checks": checks,
        "count": len(checks),
        "cleanup": clean,
    }
    if failure is not None:
        report["failed"] = failure
    print(json.dumps(report, separators=(",", ":")))
    return 0 if failure is None else 1


if __name__ == "__main__":
    sys.exit(main())
