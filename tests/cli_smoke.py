#!/usr/bin/env python3
# Copyright (c) 2026 Mana Nekoha (mananekoha114)
# SPDX-License-Identifier: MPL-2.0
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.

"""Isolated CLI/IPC/HTTP smoke checks; Python is not a runtime dependency.

No browser preparation or Google request is performed. Authentication is tested
with an intentionally unsupported Content-Type, before generation is enqueued.
"""

from __future__ import annotations

import argparse
from contextlib import closing
import json
import os
from pathlib import Path
import shutil
import socket
import sqlite3
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.request


class SmokeFailure(Exception):
    """A label-only failure, never a child output or secret-bearing exception."""


def free_port() -> int:
    with socket.socket() as listener:
        listener.bind(("127.0.0.1", 0))
        return int(listener.getsockname()[1])


class Smoke:
    def __init__(self, executable: Path, workspace: Path) -> None:
        self.executable = executable.resolve()
        workspace = workspace.resolve()
        tools = workspace / ".tools"
        if tools.is_symlink() or tools.resolve().parent != workspace:
            raise SmokeFailure("unsafe_fixture_root")
        tools.mkdir(exist_ok=True)
        self.fixture_root = tools.resolve()
        self.directory = Path(tempfile.mkdtemp(prefix="smoke-", dir=tools)).resolve()
        self.config = self.directory / "config.json"
        self.data = self.directory / "data"
        self.environment = {
            key: value for key, value in os.environ.items()
            if not key.upper().startswith("AIS2API_")
        }
        # Keep offline smoke isolated from live GitHub pricing/quota refreshes.
        self.environment["AIS2API_PRICING_URL"] = ""
        self.environment["AIS2API_QUOTA_URL"] = ""
        self.checks: list[str] = []
        self.current = "initialize"
        self.secrets: list[str] = []
        self.canary = "synthetic-cookie-canary-not-a-real-credential"
        self.proxy_user = "synthetic-proxy-user"
        self.proxy_password = "synthetic-proxy-canary"
        self.opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
        self.port = 0
        self.started = False

    def check(self, name: str, condition: bool) -> None:
        self.current = name
        if not condition:
            raise SmokeFailure(name)
        self.checks.append(name)

    def no_leak(self, text: str, *, proxy: bool = False) -> None:
        values = [self.canary, *self.secrets]
        if proxy:
            values += [self.proxy_user, self.proxy_password]
        if any(value and value in text for value in values):
            raise SmokeFailure("credential_redaction")

    def cli_raw(self, *arguments: str, stdin: str | None = None, expected_failure: bool = False,
                extra_env: dict[str, str] | None = None) -> tuple[str, str]:
        # Capture everything in memory. Never include child output in an error.
        env = {**self.environment, **extra_env} if extra_env else self.environment
        process = subprocess.Popen(
            [str(self.executable), "--config", str(self.config),
             "--data-dir", str(self.data), *arguments],
            stdin=subprocess.PIPE if stdin is not None else subprocess.DEVNULL,
            stdout=subprocess.PIPE, stderr=subprocess.PIPE,
            text=True, encoding="utf-8", errors="strict",
            env=env, cwd=self.directory,
        )
        try:
            stdout, stderr = process.communicate(input=stdin, timeout=15)
        except subprocess.TimeoutExpired:
            # subprocess.run performs a second, unbounded communicate on Windows.
            # If a background child incorrectly inherits the capture pipes that
            # would hang this harness before its finally block can stop service.
            try:
                process.kill()
            except OSError:
                pass
            process.wait(timeout=5)
            raise
        self.no_leak(stderr)
        self.no_leak(stdout)
        if bool(process.returncode) != expected_failure:
            raise SmokeFailure(self.current)
        return stdout, stderr

    def cli(self, *arguments: str, stdin: str | None = None, expected_failure: bool = False,
            extra_env: dict[str, str] | None = None) -> dict:
        stdout, stderr = self.cli_raw(
            *arguments, stdin=stdin, expected_failure=expected_failure, extra_env=extra_env)
        try:
            result = json.loads(stderr if expected_failure else stdout)
        except (ValueError, TypeError):
            raise SmokeFailure("machine_readable_cli") from None
        if not isinstance(result, dict):
            raise SmokeFailure("machine_readable_cli")
        return result

    def http(self, path: str, key: str | None = None, *, post: bool = False) -> tuple[int, dict]:
        headers = {"Authorization": "Bearer " + key} if key else {}
        if post:
            headers["Content-Type"] = "text/plain"
        request = urllib.request.Request(
            f"http://127.0.0.1:{self.port}{path}",
            data=b"" if post else None, headers=headers,
        )
        try:
            with self.opener.open(request, timeout=15) as response:
                status, body = response.status, response.read(65536)
        except urllib.error.HTTPError as error:
            status, body = error.code, error.read(65536)
        text = body.decode("utf-8")
        self.no_leak(text)
        result = json.loads(text)
        if not isinstance(result, dict):
            raise SmokeFailure("machine_readable_http")
        return status, result

    def auth_probe(self, key: str | None) -> int:
        # Recognized route -> authentication -> Content-Type validation. A valid
        # key gets 415 without enqueueing work or touching Chromium/Google.
        return self.http("/v1/chat/completions", key, post=True)[0]

    def run(self) -> None:
        self.current = "initial_configuration"
        first = self.cli("init")
        self.check("init_has_no_key", "api_key" not in first and first.get("api_key_configured") is False)
        self.check("init_has_configuration_guidance", isinstance(first.get("next_step"), str) and bool(first["next_step"]))
        # New configurations start with the public default management password,
        # which the service forces to be replaced on first sign-in.
        self.check("init_reports_default_admin_password", first.get("admin_password_default") is True
                   and isinstance(first.get("management_next_step"), str))
        self.check("init_writes_default_admin_password",
                   json.loads(self.config.read_text(encoding="utf-8")).get("admin_key") == "admin")
        database_uri = (self.data / "state.sqlite3").resolve().as_uri() + "?mode=ro"
        with closing(sqlite3.connect(database_uri, uri=True)) as database:
            stored_keys = database.execute("SELECT COUNT(*) FROM keys").fetchone()[0]
        self.check("init_has_no_database_keys", stored_keys == 0)
        configuration = json.loads(self.config.read_text(encoding="utf-8"))
        self.check("default_port", configuration.get("port") == 18451)
        self.check("initial_config_key_empty", configuration.get("api_key") == "")
        initial = "synthetic-config-key-first-not-a-real-credential"
        rotated = "synthetic-config-key-rotated-not-a-real-credential"
        self.secrets.extend([initial, rotated])
        configured_port = free_port()
        self.port = free_port()
        while self.port == configured_port:
            self.port = free_port()
        configuration.update({
            "port": configured_port,
            "bind": "127.0.0.1",
            "data_dir": str(self.data),
            "browser_executable": str(self.directory / "browser-must-not-run"),
            "proxy": f"http://{self.proxy_user}:{self.proxy_password}@127.0.0.1:9",
        })
        configuration["limits"]["queue_size"] = 4
        self.config.write_text(json.dumps(configuration), encoding="utf-8")

        self.current = "start_effective_override"
        self.environment["AIS2API_CONTINUATION_RETRY_ENABLED"] = "false"
        self.environment["AIS2API_MAX_CONTINUATION_RETRIES"] = "2"
        self.started = True  # Even a start timeout must trigger finally cleanup.
        status = self.cli("start", "--port", str(self.port))
        self.check("start_reports_running", status.get("running") is True)
        code, health = self.http("/health")
        self.check("start_port_override_reaches_http", code == 200 and health.get("status") == "alive")
        effective = self.cli("config", "show").get("config", {})
        self.check("start_continuation_retry_disabled", effective.get("continuation_retry_enabled") is False)
        self.check("start_continuation_retry_budget", effective.get("limits", {}).get("max_continuation_retries") == 2)

        self.current = "online_account_import"
        imported = self.cli("accounts", "import", "--stdin", "--name", "Synthetic smoke account",
                            stdin=f"SAPISID={self.canary}; SID=synthetic-only\r\n")
        self.check("online_cookie_import", imported.get("imported") == 1)
        accounts = self.cli("accounts", "list").get("accounts", [])
        self.check("online_account_list", len(accounts) == 1 and accounts[0].get("name") == "Synthetic smoke account")
        self.check("online_account_outputs_redacted", self.canary not in json.dumps([imported, accounts]))

        self.current = "http_authentication"
        self.check("missing_key_rejected", self.auth_probe(None) == 401)
        self.check("unconfigured_key_rejected", self.auth_probe(initial) == 401)
        code, ready = self.http("/ready")
        self.check("unconfigured_key_not_ready", code == 503 and ready.get("ready") is False)
        keys = self.cli("keys", "list")
        self.check("key_list_unconfigured", keys.get("source") == "config" and keys.get("configured") is False)
        for command in (("keys", "create", "Synthetic smoke key"), ("keys", "revoke", "synthetic-id")):
            error = self.cli(*command, expected_failure=True)
            self.check("key_" + command[1] + "_requires_config", "keys_managed_in_config" in json.dumps(error))
        # The listener override was verified above. Persist that effective port
        # before testing reloads, which deliberately refuse listener changes.
        configuration["port"] = self.port
        configuration["api_key"] = initial
        self.config.write_text(json.dumps(configuration), encoding="utf-8")
        self.cli("config", "reload")
        self.check("configured_key_accepted_before_generation", self.auth_probe(initial) == 415)
        keys = self.cli("keys", "list")
        self.check("key_list_has_config_metadata_only", keys.get("source") == "config" and keys.get("configured") is True
                   and all(field not in json.dumps(keys).lower() for field in ('"secret"', '"hash"', '"digest"')))
        configuration["api_key"] = rotated
        self.config.write_text(json.dumps(configuration), encoding="utf-8")
        self.cli("config", "reload")
        self.check("previous_key_rejected_after_reload", self.auth_probe(initial) == 401)
        self.check("rotated_key_accepted_before_generation", self.auth_probe(rotated) == 415)
        configuration["api_key"] = ""
        self.config.write_text(json.dumps(configuration), encoding="utf-8")
        self.cli("config", "reload")
        self.check("cleared_key_rejected", self.auth_probe(rotated) == 401)
        code, ready = self.http("/ready")
        self.check("cleared_key_not_ready", code == 503 and ready.get("ready") is False)
        configuration["api_key"] = rotated
        self.config.write_text(json.dumps(configuration), encoding="utf-8")
        self.cli("config", "reload")

        self.current = "configuration_redaction_reload"
        shown = self.cli("config", "show")
        self.no_leak(json.dumps(shown), proxy=True)
        self.check("config_api_key_redacted", shown.get("config", {}).get("api_key") != rotated)
        self.check("proxy_userinfo_redacted", "***@127.0.0.1:9" in shown.get("config", {}).get("proxy", ""))
        configuration["limits"]["queue_size"] = 2
        self.config.write_text(json.dumps(configuration), encoding="utf-8")
        self.check("config_validation", self.cli("config", "validate").get("valid") is True)
        reloaded = self.cli("config", "reload")
        self.check("config_reload", reloaded.get("status") == "reloaded")
        current = self.cli("config", "show").get("config", {})
        self.check("queue_size_reloaded", current.get("limits", {}).get("queue_size") == 2)
        self.check("port_override_survives_reload", current.get("port") == self.port)
        self.current = "online_stats"
        self.check("online_stats", isinstance(self.cli("stats"), dict))
        log = self.data / "service.log"
        if log.exists():
            self.no_leak(log.read_text(encoding="utf-8", errors="replace"), proxy=True)
        self.check("service_log_has_no_fixture_secrets", True)
        self.current = "stop_and_offline_status"
        self.cli("stop")
        self.wait_offline()
        self.check("stop_reports_offline", self.cli("status").get("running") is False)
        self.started = False
        self.current = "offline_cli_logs"
        ndjson_out, ndjson_err = self.cli_raw("logs", "--tail", "20", "--json")
        self.no_leak(ndjson_out, proxy=True)
        self.no_leak(ndjson_err, proxy=True)
        raw_lines = [line for line in ndjson_out.splitlines() if line.strip()]
        try:
            parsed_logs = [json.loads(line) for line in raw_lines]
        except ValueError:
            raise SmokeFailure("offline_logs_ndjson") from None
        self.check("offline_logs_ndjson",
                   0 < len(parsed_logs) <= 20
                   and all(isinstance(rec, dict) and isinstance(rec.get("event"), str)
                           for rec in parsed_logs))

        filtered_out, _ = self.cli_raw(
            "logs", "--level", "warn", "--event", "http_request", "--json")
        self.no_leak(filtered_out, proxy=True)
        filtered_lines = [line for line in filtered_out.splitlines() if line.strip()]
        try:
            filtered_logs = [json.loads(line) for line in filtered_lines]
        except ValueError:
            raise SmokeFailure("offline_logs_filtered") from None
        self.check("offline_logs_filtered",
                   len(filtered_logs) > 0
                   and all(isinstance(rec, dict)
                           and rec.get("event") == "http_request"
                           and rec.get("level") in ("warn", "error")
                           for rec in filtered_logs))

        text_out, _ = self.cli_raw("logs", "--text", "--tail", "5")
        self.no_leak(text_out, proxy=True)
        text_lines = [line for line in text_out.splitlines() if line.strip()]
        self.check("offline_logs_text",
                   0 < len(text_lines) <= 5
                   and all(not line.startswith("{") and len(line) > 15
                           and line[2] == "-" and line[8] == ":"
                           for line in text_lines))

        traversal_error = self.cli("logs", "--source", "../config.json", expected_failure=True)
        self.check("logs_path_traversal_rejected",
                   traversal_error.get("error", {}).get("code") == 404
                   and traversal_error.get("error", {}).get("reason") == "log_missing")

        self.current = "env_log_level_override"
        shown_warn = self.cli("config", "show", extra_env={"AIS2API_LOG_LEVEL": "warn"})
        self.check("env_log_level_warn_applied",
                   shown_warn.get("config", {}).get("logging", {}).get("level") == "warn")
        self.current = "stop_and_offline_status"
        repeated = self.cli("init")
        self.check("init_existing_key_not_output", "api_key" not in repeated and repeated.get("api_key_configured") is True)
        self.check("init_preserves_configured_key", json.loads(self.config.read_text(encoding="utf-8")).get("api_key") == rotated)
        legacy = json.loads(self.config.read_text(encoding="utf-8"))
        legacy.pop("api_key")
        self.config.write_text(json.dumps(legacy), encoding="utf-8")
        migrated = self.cli("init")
        saved = json.loads(self.config.read_text(encoding="utf-8"))
        self.check("legacy_config_gets_empty_key_without_generation",
                   migrated.get("api_key_configured") is False and "api_key" not in migrated
                   and saved.get("api_key") == "" and saved.get("port") == self.port)

    def wait_offline(self) -> None:
        deadline = time.monotonic() + 15
        while time.monotonic() < deadline:
            try:
                if self.cli("status").get("running") is False:
                    # An offline management command must acquire InstanceLock.
                    # This proves the old service released database ownership.
                    if self.cli("config", "validate").get("valid") is True:
                        return
            except (SmokeFailure, subprocess.TimeoutExpired):
                pass
            time.sleep(0.2)
        raise SmokeFailure("service_exit_timeout")

    def cleanup(self) -> bool:
        try:
            if self.started:
                try:
                    self.cli("stop")
                except (SmokeFailure, subprocess.TimeoutExpired):
                    pass
                self.wait_offline()
            # Resolve and verify the exact test-owned subtree before removal.
            target = self.directory.resolve()
            if target.parent != self.fixture_root or not target.name.startswith("smoke-"):
                return False
            shutil.rmtree(target)
            return True
        except Exception:
            # Keep owned files if the service cannot be proven stopped.
            return False


def main() -> int:
    workspace = Path(__file__).resolve().parent.parent
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--exe", type=Path, default=workspace / "build/windows/ais2api.exe")
    args = parser.parse_args()
    smoke = None
    failure = None
    try:
        smoke = Smoke(args.exe, workspace)
        smoke.run()
    except Exception:
        # Do not print exception text, child output, headers, secrets or traces.
        failure = smoke.current if smoke else "initialize"
    finally:
        clean = smoke.cleanup() if smoke else True
    if not clean:
        failure = "cleanup_not_confirmed"
    checks = smoke.checks if smoke else []
    report = {"ok": failure is None, "checks": checks,
              "count": len(checks), "cleanup": clean}
    if failure:
        report["failed"] = failure
    print(json.dumps(report, separators=(",", ":")))
    return int(failure is not None)


if __name__ == "__main__":
    sys.exit(main())
