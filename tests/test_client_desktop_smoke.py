#!/usr/bin/env python3
# Copyright (c) 2026 Mana Nekoha (mananekoha114)
# SPDX-License-Identifier: MPL-2.0
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.

"""Unit tests for tests/client_desktop_smoke.py ACP v2 wire, vault, WS, and IPC helpers."""

from __future__ import annotations

import base64
import hashlib
import io
import json
import os
from pathlib import Path
import socket
import struct
import sys
import threading
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parent))
import client_desktop_smoke as smoke


class MemoryTransport(smoke.AcpTransport):
    """In-memory byte-stream transport for testing AcpSession fragmentation & event skipping."""

    def __init__(self, incoming: bytes) -> None:
        self._in = bytearray(incoming)
        self.sent = bytearray()
        self.closed = False

    def send_all(self, data: bytes) -> None:
        self.sent.extend(data)

    def recv_exact(self, n: int) -> bytes:
        if len(self._in) < n:
            raise smoke.AcpProtocolError("eof")
        out = bytes(self._in[:n])
        del self._in[:n]
        return out

    def close(self) -> None:
        self.closed = True


class TestAcpWireAndVault(unittest.TestCase):
    def test_selftest_mode_passes(self) -> None:
        checks = smoke.run_selftest()
        self.assertGreaterEqual(len(checks), 8)

    def test_main_selftest_cli_json(self) -> None:
        buf = io.StringIO()
        old_stdout = sys.stdout
        try:
            sys.stdout = buf
            rc = smoke.main(["--selftest"])
        finally:
            sys.stdout = old_stdout
        self.assertEqual(rc, 0)
        report = json.loads(buf.getvalue().strip())
        self.assertTrue(report["ok"])
        self.assertTrue(report["cleanup"])
        self.assertEqual(report["count"], len(report["checks"]))

    def test_acp_frame_edge_cases(self) -> None:
        empty_ping = smoke.encode_frame(smoke.FrameType.PING, 0, b"")
        self.assertEqual(len(empty_ping), smoke.ACP_HEADER_BYTES)
        ftype, sid, plen = smoke.decode_header(empty_ping)
        self.assertEqual((ftype, sid, plen), (smoke.FrameType.PING, 0, 0))

        with self.assertRaises(smoke.AcpProtocolError):
            smoke.encode_frame(0x77, 0, b"")
        with self.assertRaises(smoke.AcpProtocolError):
            smoke.encode_frame(smoke.FrameType.RPC_REQUEST, 1, b"x" * (smoke.ACP_MAX_PAYLOAD_BYTES + 1))

    def test_acp_session_skips_event_push_and_allocates_odd_stream_ids(self) -> None:
        event_frame = smoke.encode_json_frame(
            smoke.FrameType.EVENT_PUSH,
            0,
            {"topic": "service.state", "seq": 1, "timestamp_ms": 1764345600000, "data": {"running": True}},
        )
        resp_frame = smoke.encode_json_frame(
            smoke.FrameType.RPC_RESPONSE,
            1,
            {"ok": True, "data": {"running": True}},
        )
        transport = MemoryTransport(event_frame + resp_frame)
        with smoke.AcpSession(transport) as session:
            result = session.rpc("domain.status")
            self.assertTrue(result["ok"])
            self.assertEqual(len(session.events), 1)
            self.assertEqual(session.events[0]["topic"], "service.state")
            self.assertEqual(session.alloc_stream_id(), 3)
        self.assertTrue(transport.closed)

    def test_vault_roundtrip_and_validation(self) -> None:
        plaintext = json.dumps(
            {
                "version": 1,
                "exported_at": 1764345600,
                "accounts": [{"name": "Synthetic", "email": "test@example.com"}],
                "model_catalog": None,
            }
        ).encode("utf-8")
        blob = smoke.vault_seal_bytes(plaintext, "synthetic-vault-pass-2026", iterations=100000)
        hdr = smoke.parse_vault_header(blob)
        self.assertEqual(hdr["iterations"], 100000)
        self.assertEqual(smoke.vault_open_bytes(blob, "synthetic-vault-pass-2026"), plaintext)

        with self.assertRaises(ValueError):
            smoke.vault_seal_bytes(plaintext, "short", iterations=100000)
        with self.assertRaises(ValueError):
            smoke.vault_seal_bytes(plaintext, "valid-passphrase", iterations=50000)
        with self.assertRaises(ValueError):
            smoke.parse_vault_header(b"BADMAGIC" + b"\x00" * 56)

    def test_ws_transport_loopback_handshake_and_fragmentation(self) -> None:
        server_sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        server_sock.bind(("127.0.0.1", 0))
        server_sock.listen(1)
        port = server_sock.getsockname()[1]
        errors: list[Exception] = []

        def _server_worker() -> None:
            try:
                conn, _ = server_sock.accept()
                with conn:
                    conn.settimeout(5.0)
                    raw = bytearray()
                    while b"\r\n\r\n" not in raw:
                        chunk = conn.recv(4096)
                        if not chunk:
                            return
                        raw.extend(chunk)
                    lines = raw.decode("iso-8859-1").split("\r\n")
                    key = ""
                    for line in lines[1:]:
                        if line.lower().startswith("sec-websocket-key:"):
                            key = line.split(":", 1)[1].strip()
                    accept = smoke.ws_compute_accept(key)
                    conn.sendall(
                        (
                            "HTTP/1.1 101 Switching Protocols\r\n"
                            "Upgrade: websocket\r\n"
                            "Connection: Upgrade\r\n"
                            f"Sec-WebSocket-Accept: {accept}\r\n\r\n"
                        ).encode("ascii")
                    )

                    def _recv_exact(n: int) -> bytes:
                        buf = bytearray()
                        while len(buf) < n:
                            c = conn.recv(n - len(buf))
                            if not c:
                                raise EOFError
                            buf.extend(c)
                        return bytes(buf)

                    # Read client Ping frame over WS
                    fin, opcode, ws_payload = smoke.ws_decode_frame(_recv_exact)
                    assert fin and opcode == 0x02
                    ftype, sid, plen = smoke.decode_header(ws_payload[:12])
                    assert ftype == smoke.FrameType.PING and sid == 0
                    ping_body = ws_payload[12 : 12 + plen]
                    pong_acp = smoke.encode_frame(smoke.FrameType.PONG, 0, ping_body)
                    # Reply in two fragmented unmasked server WebSocket frames + a WS ping control frame
                    half = len(pong_acp) // 2
                    ws_ping = bytes([0x89, 2]) + b"hi"
                    frag1 = bytes([0x02, half]) + pong_acp[:half]
                    frag2 = bytes([0x80, len(pong_acp) - half]) + pong_acp[half:]
                    conn.sendall(ws_ping + frag1 + frag2)
                    # Consume client's automatic WS Pong reply
                    pfin, pop, pdata = smoke.ws_decode_frame(_recv_exact)
                    assert pfin and pop == 0x0A and pdata == b"hi"
            except Exception as exc:
                errors.append(exc)
            finally:
                server_sock.close()

        thread = threading.Thread(target=_server_worker, daemon=True)
        thread.start()
        try:
            with smoke.AcpSession(smoke.WsAcpTransport("127.0.0.1", port, "/api/acp/v1", timeout=5.0)) as ws:
                echoed = ws.ping(b"fragmented-ws-echo")
                self.assertEqual(echoed, b"fragmented-ws-echo")
        finally:
            thread.join(timeout=5.0)
        self.assertEqual(errors, [])

    def test_http_ws_upgrade_probe_403(self) -> None:
        server_sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        server_sock.bind(("127.0.0.1", 0))
        server_sock.listen(1)
        port = server_sock.getsockname()[1]

        def _reject_worker() -> None:
            try:
                conn, _ = server_sock.accept()
                with conn:
                    conn.settimeout(5.0)
                    conn.recv(4096)
                    body = b'{"error":{"code":"admin_http_disabled"}}'
                    conn.sendall(
                        (
                            "HTTP/1.1 403 Forbidden\r\n"
                            "Content-Type: application/json\r\n"
                            f"Content-Length: {len(body)}\r\n"
                            "Connection: close\r\n\r\n"
                        ).encode("ascii")
                        + body
                    )
            finally:
                server_sock.close()

        thread = threading.Thread(target=_reject_worker, daemon=True)
        thread.start()
        try:
            status, body = smoke.http_ws_upgrade_probe("127.0.0.1", port, "/api/acp/v1", timeout=5.0)
            self.assertEqual(status, 403)
            self.assertEqual(json.loads(body.decode("utf-8"))["error"]["code"], "admin_http_disabled")
        finally:
            thread.join(timeout=5.0)

    def test_short_temp_dir_cleanup(self) -> None:
        d = smoke.make_short_temp_dir("a2s-")
        try:
            self.assertTrue(d.is_dir())
            if os.name != "nt":
                sock_path = str(d / "a" / "d" / "acp.sock")
                self.assertLess(len(sock_path.encode("utf-8")), 108)
        finally:
            d.rmdir()

    def test_local_ipc_transport_loopback(self) -> None:
        if os.name == "nt":
            import ctypes
            import secrets as _secrets

            pipe_name = rf"\\.\pipe\ais2api-smoke-ut-{_secrets.token_hex(8)}"
            k32 = ctypes.WinDLL("kernel32", use_last_error=True)
            k32.CreateNamedPipeW.argtypes = [
                ctypes.c_wchar_p, ctypes.c_uint32, ctypes.c_uint32,
                ctypes.c_uint32, ctypes.c_uint32, ctypes.c_uint32,
                ctypes.c_uint32, ctypes.c_void_p,
            ]
            k32.CreateNamedPipeW.restype = ctypes.c_void_p
            k32.ConnectNamedPipe.argtypes = [ctypes.c_void_p, ctypes.c_void_p]
            k32.ConnectNamedPipe.restype = ctypes.c_int
            k32.ReadFile.argtypes = [
                ctypes.c_void_p, ctypes.c_void_p, ctypes.c_uint32,
                ctypes.POINTER(ctypes.c_uint32), ctypes.c_void_p,
            ]
            k32.ReadFile.restype = ctypes.c_int
            k32.WriteFile.argtypes = [
                ctypes.c_void_p, ctypes.c_void_p, ctypes.c_uint32,
                ctypes.POINTER(ctypes.c_uint32), ctypes.c_void_p,
            ]
            k32.WriteFile.restype = ctypes.c_int
            k32.DisconnectNamedPipe.argtypes = [ctypes.c_void_p]
            k32.DisconnectNamedPipe.restype = ctypes.c_int
            k32.FlushFileBuffers.argtypes = [ctypes.c_void_p]
            k32.FlushFileBuffers.restype = ctypes.c_int
            k32.CloseHandle.argtypes = [ctypes.c_void_p]
            k32.CloseHandle.restype = ctypes.c_int

            pipe = k32.CreateNamedPipeW(
                pipe_name,
                0x00000003,  # PIPE_ACCESS_DUPLEX
                0x00000008,  # PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS
                1,
                4096,
                4096,
                0,
                None,
            )
            self.assertNotEqual(pipe, ctypes.c_void_p(-1).value)
            errors: list[Exception] = []

            def _pipe_server() -> None:
                try:
                    k32.ConnectNamedPipe(pipe, None)
                    buf = ctypes.create_string_buffer(64)
                    read_n = ctypes.c_uint32(0)
                    ok = k32.ReadFile(pipe, buf, 64, ctypes.byref(read_n), None)
                    assert ok and read_n.value >= smoke.ACP_HEADER_BYTES
                    raw = buf.raw[: read_n.value]
                    ftype, sid, plen = smoke.decode_header(raw[: smoke.ACP_HEADER_BYTES])
                    assert ftype == smoke.FrameType.PING and sid == 0
                    payload = raw[smoke.ACP_HEADER_BYTES : smoke.ACP_HEADER_BYTES + plen]
                    pong = smoke.encode_frame(smoke.FrameType.PONG, 0, payload)
                    written = ctypes.c_uint32(0)
                    assert k32.WriteFile(pipe, pong, len(pong), ctypes.byref(written), None)
                    k32.FlushFileBuffers(pipe)
                except Exception as exc:
                    errors.append(exc)
                finally:
                    k32.DisconnectNamedPipe(pipe)
                    k32.CloseHandle(pipe)

            t = threading.Thread(target=_pipe_server, daemon=True)
            t.start()
            try:
                with smoke.AcpSession(smoke.WinNamedPipeTransport(pipe_name, timeout=5.0)) as ipc:
                    self.assertEqual(ipc.ping(b"win-pipe-ok"), b"win-pipe-ok")
            finally:
                t.join(timeout=5.0)
            self.assertEqual(errors, [])
        else:
            d = smoke.make_short_temp_dir("a2s-")
            sock_path = str(d / "acp.sock")
            srv = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
            srv.bind(sock_path)
            srv.listen(1)
            errors = []

            def _unix_server() -> None:
                try:
                    conn, _ = srv.accept()
                    with conn:
                        hdr = conn.recv(smoke.ACP_HEADER_BYTES)
                        ftype, sid, plen = smoke.decode_header(hdr)
                        assert ftype == smoke.FrameType.PING and sid == 0
                        payload = conn.recv(plen)
                        conn.sendall(smoke.encode_frame(smoke.FrameType.PONG, 0, payload))
                except Exception as exc:
                    errors.append(exc)
                finally:
                    srv.close()

            t = threading.Thread(target=_unix_server, daemon=True)
            t.start()
            try:
                with smoke.AcpSession(smoke.UnixAcpTransport(sock_path, timeout=5.0)) as ipc:
                    self.assertEqual(ipc.ping(b"unix-sock-ok"), b"unix-sock-ok")
            finally:
                t.join(timeout=5.0)
                if os.path.exists(sock_path):
                    os.unlink(sock_path)
                d.rmdir()
            self.assertEqual(errors, [])


if __name__ == "__main__":
    unittest.main()
