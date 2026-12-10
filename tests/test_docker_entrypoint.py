#!/usr/bin/env python3
# Copyright (c) 2026 ais2api contributors
# SPDX-License-Identifier: MPL-2.0
"""Offline contract tests for docker/entrypoint.sh using a stub ais2api binary."""
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parent.parent
ENTRYPOINT = ROOT / 'docker' / 'entrypoint.sh'

STUB = r'''#!/bin/sh
printf '%s\n' "$*" >> "$STUB_LOG"
printf '%s:%s\n' "$1" "${AIS2API_ADMIN_KEY-__UNSET__}" >> "$STUB_ENV_LOG"
case "$1" in
  init)
    # Create the config file if --config was passed so subsequent checks see it.
    prev=
    for arg in "$@"; do
      if [ "$prev" = "--config" ]; then
        mkdir -p "$(dirname "$arg")"
        printf '{"version":1}\n' > "$arg"
        prev=
        continue
      fi
      case "$arg" in
        --config) prev=--config ;;
        --config=*)
          cfg=${arg#--config=}
          mkdir -p "$(dirname "$cfg")"
          printf '{"version":1}\n' > "$cfg"
          ;;
      esac
    done
    echo '{"initialized":true,"api_key_configured":false,"admin_password_default":false}'
    ;;
  doctor)
    echo "{\"browser_exists\":${STUB_BROWSER:-false},\"camoufox\":{},\"fpgen_model\":{}}"
    ;;
  setup)
    echo '{"status":"prepared"}'
    ;;
  serve)
    echo 'serving'
    ;;
  version)
    echo '{"version":"0.3.0"}'
    ;;
  help|-h|--help)
    echo 'ais2api: Gemini and OpenAI gateway'
    ;;
  *)
    exit 9
    ;;
esac
'''


def _find_posix_sh():
    found = shutil.which('sh')
    if found:
        return found, None
    if os.name == 'nt':
        program_files = Path(os.environ.get('ProgramFiles', r'C:\Program Files'))
        for sh_path in (
            program_files / 'Git' / 'usr' / 'bin' / 'sh.exe',
            program_files / 'Git' / 'bin' / 'sh.exe',
        ):
            if sh_path.is_file():
                usr_bin = program_files / 'Git' / 'usr' / 'bin'
                return str(sh_path), str(usr_bin) if usr_bin.is_dir() else str(sh_path.parent)
    return None, None


POSIX_SH, EXTRA_SH_BIN = _find_posix_sh()


def _to_shell_path(path: Path) -> str:
    return path.as_posix()


class EntrypointStaticTests(unittest.TestCase):
    def test_entrypoint_uses_posix_shebang_and_lf_line_endings(self):
        raw = ENTRYPOINT.read_bytes()
        self.assertNotIn(b'\r\n', raw, 'docker/entrypoint.sh must use LF line endings')
        self.assertTrue(raw.startswith(b'#!/bin/sh\n'))


@unittest.skipUnless(POSIX_SH, 'POSIX sh is required')
class DockerEntrypointTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(dir=os.environ.get('TMPDIR'))
        self.addCleanup(self.temp.cleanup)
        root = Path(self.temp.name)
        self.data_dir = root / 'data'
        self.data_dir.mkdir()
        self.stub = root / 'stub-ais2api'
        self.stub.write_text(STUB, encoding='utf-8', newline='\n')
        self.stub.chmod(0o755)
        self.log = root / 'calls.log'
        self.env_log = root / 'env.log'

    def run_entrypoint(self, *args, prepend_path=None, **environment):
        env = {
            key: value
            for key, value in os.environ.items()
            if not key.startswith('AIS2API_') and not key.startswith('STUB_')
        }
        path_parts = []
        if prepend_path:
            path_parts.append(str(prepend_path))
        if EXTRA_SH_BIN:
            path_parts.append(EXTRA_SH_BIN)
        if env.get('PATH'):
            path_parts.append(env['PATH'])
        env['PATH'] = os.pathsep.join(path_parts)
        env.update(
            AIS2API_BIN=_to_shell_path(self.stub),
            AIS2API_DATA_DIR=_to_shell_path(self.data_dir),
            STUB_LOG=_to_shell_path(self.log),
            STUB_ENV_LOG=_to_shell_path(self.env_log),
            **environment,
        )
        result = subprocess.run(
            [POSIX_SH, _to_shell_path(ENTRYPOINT), *args],
            env=env,
            stdin=subprocess.DEVNULL,
            capture_output=True,
            timeout=60,
        )
        calls = self.log.read_text(encoding='utf-8').splitlines() if self.log.exists() else []
        env_calls = self.env_log.read_text(encoding='utf-8').splitlines() if self.env_log.exists() else []
        return (
            result.returncode,
            result.stdout.decode('utf-8'),
            result.stderr.decode('utf-8'),
            calls,
            env_calls,
        )

    def test_default_startup_generates_admin_key_runs_setup_and_serves(self):
        code, out, err, calls, env_calls = self.run_entrypoint()
        config = _to_shell_path(self.data_dir / 'config.json')
        data = _to_shell_path(self.data_dir)
        self.assertEqual(code, 0, err)
        self.assertEqual(
            calls,
            [
                f'init --config {config} --data-dir {data} --bind 0.0.0.0 --port 18451',
                f'doctor --config {config}',
                f'setup --yes --config {config}',
                f'serve --config {config}',
            ],
        )
        match = re.search(r'^ais2api: generated management password: ([0-9a-f]{48})$', err, re.M)
        self.assertIsNotNone(match, f'missing generated password in stderr: {err!r}')
        generated = match.group(1)
        self.assertIn(f'init:{generated}', env_calls)
        self.assertIn('serve:__UNSET__', env_calls)
        self.assertEqual(out.strip(), 'serving')

    def test_skip_setup_skips_doctor_and_setup(self):
        for value in ('1', 'TRUE', 'Yes', 'on'):
            with self.subTest(AIS2API_SKIP_SETUP=value):
                for file_path in (self.log, self.env_log, self.data_dir / 'config.json'):
                    if file_path.exists():
                        file_path.unlink()
                code, out, err, calls, _ = self.run_entrypoint(AIS2API_SKIP_SETUP=value)
                config = _to_shell_path(self.data_dir / 'config.json')
                data = _to_shell_path(self.data_dir)
                self.assertEqual(code, 0, err)
                self.assertEqual(
                    calls,
                    [
                        f'init --config {config} --data-dir {data} --bind 0.0.0.0 --port 18451',
                        f'serve --config {config}',
                    ],
                )
                self.assertEqual(out.strip(), 'serving')

    def test_setup_backend_spidermonkey_passes_backend_flag(self):
        code, out, err, calls, _ = self.run_entrypoint(AIS2API_SETUP_BACKEND='spidermonkey')
        config = _to_shell_path(self.data_dir / 'config.json')
        data = _to_shell_path(self.data_dir)
        self.assertEqual(code, 0, err)
        self.assertEqual(
            calls,
            [
                f'init --config {config} --data-dir {data} --bind 0.0.0.0 --port 18451',
                f'doctor --config {config}',
                f'setup --yes --backend spidermonkey --config {config}',
                f'serve --config {config}',
            ],
        )
        self.assertEqual(out.strip(), 'serving')

    def test_invalid_setup_backend_exits_nonzero_with_error(self):
        code, _, err, calls, _ = self.run_entrypoint(AIS2API_SETUP_BACKEND='invalid-engine')
        self.assertNotEqual(code, 0)
        self.assertIn('AIS2API_SETUP_BACKEND', err)
        self.assertEqual(calls, [])

    def test_flag_arguments_forward_to_serve(self):
        code, out, err, calls, _ = self.run_entrypoint(
            '--port', '18460', '--headless=false', AIS2API_SKIP_SETUP='1'
        )
        config = _to_shell_path(self.data_dir / 'config.json')
        data = _to_shell_path(self.data_dir)
        self.assertEqual(code, 0, err)
        self.assertEqual(
            calls,
            [
                f'init --config {config} --data-dir {data} --bind 0.0.0.0 --port 18451',
                f'serve --config {config} --port 18460 --headless=false',
            ],
        )
        self.assertEqual(out.strip(), 'serving')

    def test_serve_subcommand_forwards_custom_config_without_duplication(self):
        custom = _to_shell_path(self.data_dir / 'alt' / 'custom.json')
        data = _to_shell_path(self.data_dir)
        code, out, err, calls, _ = self.run_entrypoint(
            'serve', '--config', custom, '--port', '18470', AIS2API_SKIP_SETUP='1'
        )
        self.assertEqual(code, 0, err)
        self.assertEqual(
            calls,
            [
                f'init --config {custom} --data-dir {data} --bind 0.0.0.0 --port 18451',
                f'serve --config {custom} --port 18470',
            ],
        )
        self.assertEqual(out.strip(), 'serving')

    def test_serve_subcommand_without_config_appends_default_config(self):
        config = _to_shell_path(self.data_dir / 'config.json')
        data = _to_shell_path(self.data_dir)
        code, out, err, calls, _ = self.run_entrypoint(
            'serve', '--port', '18471', AIS2API_SKIP_SETUP='1'
        )
        self.assertEqual(code, 0, err)
        self.assertEqual(
            calls,
            [
                f'init --config {config} --data-dir {data} --bind 0.0.0.0 --port 18451',
                f'serve --config {config} --port 18471',
            ],
        )
        self.assertEqual(out.strip(), 'serving')

    def test_subcommands_passthrough_without_init_or_setup(self):
        config = _to_shell_path(self.data_dir / 'config.json')
        for argv, expected_call in (
            (('doctor', '--config', config), f'doctor --config {config}'),
            (('version',), 'version'),
            (('help',), 'help'),
            (('-h',), '-h'),
            (('--help',), '--help'),
        ):
            with self.subTest(argv=argv):
                if self.log.exists():
                    self.log.unlink()
                code, _, err, calls, _ = self.run_entrypoint(*argv)
                self.assertEqual(code, 0, err)
                self.assertEqual(calls, [expected_call])
                self.assertFalse((self.data_dir / 'config.json').exists())

    def test_external_commands_passthrough_directly(self):
        code, out, err, calls, _ = self.run_entrypoint('sh', '-c', 'printf passthrough-ok')
        self.assertEqual(code, 0, err)
        self.assertEqual(out, 'passthrough-ok')
        self.assertEqual(calls, [])

        code, out, err, calls, _ = self.run_entrypoint('echo', 'hello-container')
        self.assertEqual(code, 0, err)
        self.assertEqual(out.strip(), 'hello-container')
        self.assertEqual(calls, [])

    def test_root_mode_repairs_ownership_and_drops_privileges_via_setpriv(self):
        fake_bin = Path(self.temp.name) / 'fake-root-bin'
        fake_bin.mkdir()
        priv_log = Path(self.temp.name) / 'setpriv.log'
        find_log = Path(self.temp.name) / 'find.log'

        fake_id = fake_bin / 'id'
        fake_id.write_text('#!/bin/sh\necho 0\n', encoding='utf-8', newline='\n')
        fake_id.chmod(0o755)

        fake_find = fake_bin / 'find'
        fake_find.write_text(
            '#!/bin/sh\nprintf "%s\\n" "$*" >> "$FAKE_FIND_LOG"\n',
            encoding='utf-8',
            newline='\n',
        )
        fake_find.chmod(0o755)

        fake_setpriv = fake_bin / 'setpriv'
        fake_setpriv.write_text(
            '#!/bin/sh\n'
            'printf "%s\\n" "$*" >> "$FAKE_SETPRIV_LOG"\n'
            'while [ "$#" -gt 0 ]; do\n'
            '  case "$1" in\n'
            '    --*) shift ;;\n'
            '    *) break ;;\n'
            '  esac\n'
            'done\n'
            'exec "$@"\n',
            encoding='utf-8',
            newline='\n',
        )
        fake_setpriv.chmod(0o755)

        code, out, err, calls, _ = self.run_entrypoint(
            prepend_path=fake_bin,
            AIS2API_SKIP_SETUP='1',
            FAKE_SETPRIV_LOG=_to_shell_path(priv_log),
            FAKE_FIND_LOG=_to_shell_path(find_log),
        )
        self.assertEqual(code, 0, err)
        self.assertEqual(out.strip(), 'serving')
        self.assertEqual(len(calls), 2)

        find_calls = find_log.read_text(encoding='utf-8').splitlines()
        self.assertEqual(len(find_calls), 1)
        self.assertIn('! -uid 10001 -o ! -gid 10001', find_calls[0])
        self.assertIn('chown -h 10001:10001', find_calls[0])

        setpriv_calls = priv_log.read_text(encoding='utf-8').splitlines()
        self.assertEqual(len(setpriv_calls), 2)
        for line in setpriv_calls:
            self.assertTrue(
                line.startswith(
                    '--reuid=10001 --regid=10001 --clear-groups --inh-caps=-all env HOME=/home/ais2api '
                ),
                f'unexpected setpriv invocation: {line!r}',
            )


if __name__ == '__main__':
    unittest.main()
