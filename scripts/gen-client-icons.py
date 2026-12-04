#!/usr/bin/env python3
# Copyright (c) 2026 Mana Nekoha (mananekoha114)
# SPDX-License-Identifier: MPL-2.0
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.
"""Generate the client icon resources from the Fluent System Icons used by the WebUI.

Reads the icon list of webui/src/icons.ts (its `regular` and `filled` maps) plus the
client-only extras below, loads each <name>_20_<style>.svg from the WebUI's installed
@fluentui/svg-icons package, and writes one StreamGeometry per icon to
client/src/Ais2Api.Client.UI/Themes/Icons.axaml: `Icon.<name>` for the regular style and
`Icon.<name>.filled` for the filled style. The generated file is committed, so building
the client never needs node_modules.

Usage:
  python scripts/gen-client-icons.py           regenerate Icons.axaml
  python scripts/gen-client-icons.py --check   exit 1 if Icons.axaml is out of date
  python scripts/gen-client-icons.py --selftest

Needs `npm ci` in webui/ first (except for --selftest). Standard library only.
"""

from __future__ import annotations

import argparse
import json
import re
import sys
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parent.parent
ICONS_TS = REPO_ROOT / 'webui' / 'src' / 'icons.ts'
PACKAGE_DIR = REPO_ROOT / 'webui' / 'node_modules' / '@fluentui' / 'svg-icons'
OUTPUT = REPO_ROOT / 'client' / 'src' / 'Ais2Api.Client.UI' / 'Themes' / 'Icons.axaml'

# Icons the client uses beyond the WebUI set: language and shortcut settings, notifications,
# the usage trend, remote gateways, and filled navigation icons for the workspace and More pages.
CLIENT_EXTRAS: dict[str, tuple[str, ...]] = {
    'regular': ('alert', 'arrow_left', 'arrow_trending_lines', 'cloud', 'keyboard', 'local_language'),
    'filled': ('alert', 'more_horizontal', 'server'),
}

IMPORT_RE = re.compile(
    r"^import\s+(?P<ident>\w+)\s+from\s+'@fluentui/svg-icons/icons/(?P<file>[a-z0-9_]+)_20_(?P<style>regular|filled)\.svg\?raw'",
    re.MULTILINE)
MAP_RE = r'const\s+{name}\b[^=]*=\s*\{{(?P<body>.*?)\n\}}'
ENTRY_RE = re.compile(r'^\s*(?P<key>[a-z0-9_]+)\s*:\s*(?P<ident>\w+)\s*,?\s*$', re.MULTILINE)
SVG_PATH_RE = re.compile(r'<path\b(?P<attrs>[^>]*)/?>')
SVG_D_RE = re.compile(r'\sd="(?P<d>[^"]*)"')
SVG_BAD_RE = re.compile(r'fill-rule|clip-rule|transform|<g\b|<circle|<rect|<ellipse|<line|<poly|<use\b')
NUMBER_RE = re.compile(r'[+-]?(?:\d+\.?\d*|\.\d+)(?:[eE][+-]?\d+)?')

# Parameters per SVG path command; arc flags are parameters 3 and 4 of A.
COMMAND_ARGS = {'M': 2, 'L': 2, 'T': 2, 'H': 1, 'V': 1, 'C': 6, 'S': 4, 'Q': 4, 'A': 7, 'Z': 0}


def read_webui_icons(source: str) -> dict[str, list[tuple[str, str]]]:
    """Return {'regular': [(name, file)], 'filled': [...]} from the text of icons.ts."""
    imports = {m['ident']: (m['file'], m['style']) for m in IMPORT_RE.finditer(source)}
    result: dict[str, list[tuple[str, str]]] = {}
    for style in ('regular', 'filled'):
        block = re.search(MAP_RE.format(name=style), source, re.DOTALL)
        if block is None:
            raise ValueError(f'icons.ts: map "{style}" not found')
        entries = []
        for entry in ENTRY_RE.finditer(block['body']):
            ident = entry['ident']
            if ident not in imports:
                raise ValueError(f'icons.ts: {style}.{entry["key"]} uses unknown import {ident}')
            file, file_style = imports[ident]
            if file_style != style:
                raise ValueError(f'icons.ts: {style}.{entry["key"]} imports a {file_style} icon')
            entries.append((entry['key'], file))
        if not entries:
            raise ValueError(f'icons.ts: map "{style}" is empty')
        result[style] = entries
    return result


def tokenize_path(d: str) -> list[tuple[str, list[str]]]:
    """Split SVG path data into (command, args) segments with one command per segment.

    Handles implicit command repetition, implicit lineto after moveto, numbers without
    separators (".5.5", "0-.66") and packed arc flags ("0 011.5").
    """
    segments: list[tuple[str, list[str]]] = []
    i, n = 0, len(d)
    command: str | None = None

    def skip_separators() -> None:
        nonlocal i
        while i < n and d[i] in ' ,\t\r\n':
            i += 1

    def read_number() -> str:
        nonlocal i
        skip_separators()
        match = NUMBER_RE.match(d, i)
        if match is None:
            raise ValueError(f'expected a number at offset {i}: {d[i:i + 16]!r}')
        i = match.end()
        return match.group(0)

    def read_flag() -> str:
        nonlocal i
        skip_separators()
        if i >= n or d[i] not in '01':
            raise ValueError(f'expected an arc flag at offset {i}: {d[i:i + 16]!r}')
        i += 1
        return d[i - 1]

    while True:
        skip_separators()
        if i >= n:
            break
        if d[i].isalpha():
            command = d[i]
            i += 1
            if command.upper() not in COMMAND_ARGS:
                raise ValueError(f'unsupported path command {command!r}')
            if command in 'Zz':
                segments.append((command, []))
                continue
        elif command is None or command in 'Zz':
            raise ValueError(f'path data needs a command at offset {i}: {d[i:i + 16]!r}')

        upper = command.upper()
        args = [read_flag() if upper == 'A' and k in (3, 4) else read_number()
                for k in range(COMMAND_ARGS[upper])]
        segments.append((command, args))
        if upper == 'M':
            command = 'L' if command == 'M' else 'l'
    if not segments or segments[0][0] not in 'Mm':
        raise ValueError('path data must start with a moveto')
    return segments


def to_avalonia_geometry(d: str) -> str:
    """Avalonia path markup: nonzero fill (F1, the SVG default) and explicit separators."""
    parts = [command + ','.join(args) for command, args in tokenize_path(d)]
    return 'F1 ' + ' '.join(parts)


def svg_path_data(svg: str, label: str) -> str:
    if SVG_BAD_RE.search(svg):
        raise ValueError(f'{label}: unsupported SVG features (only plain <path> elements are converted)')
    paths = [SVG_D_RE.search(m['attrs']) for m in SVG_PATH_RE.finditer(svg)]
    if not paths or any(p is None for p in paths):
        raise ValueError(f'{label}: no path data')
    if 'viewBox="0 0 20 20"' not in svg:
        raise ValueError(f'{label}: expected a 20x20 viewBox')
    return ' '.join(p['d'] for p in paths if p is not None)


def build_icon_list(webui: dict[str, list[tuple[str, str]]]) -> list[tuple[str, str, str]]:
    """Return sorted (resource key, file stem, style) for every icon to generate."""
    icons: dict[str, tuple[str, str]] = {}
    for style in ('regular', 'filled'):
        names = [(name, file) for name, file in webui[style]]
        names += [(name, name) for name in CLIENT_EXTRAS[style]]
        for name, file in names:
            key = f'Icon.{name}' if style == 'regular' else f'Icon.{name}.filled'
            existing = icons.get(key)
            if existing is not None and existing != (file, style):
                raise ValueError(f'{key} maps to both {existing[0]} and {file}')
            icons[key] = (file, style)
    regular_names = {key.removeprefix('Icon.') for key, (_, style) in icons.items() if style == 'regular'}
    for key, (_, style) in icons.items():
        if style == 'filled' and key.removeprefix('Icon.').removesuffix('.filled') not in regular_names:
            raise ValueError(f'{key} has no regular counterpart')
    return sorted((key, file, style) for key, (file, style) in icons.items())


def render(package_version: str, entries: list[tuple[str, str]]) -> str:
    lines = [
        '<!--',
        f'  Generated by scripts/gen-client-icons.py from @fluentui/svg-icons {package_version}',
        '  (Fluent System Icons, MIT License, Copyright (c) 2020 Microsoft Corporation; see',
        '  licenses/client/Fluent-System-Icons-LICENSE.txt). Do not edit: add icons to webui/src/icons.ts',
        '  or CLIENT_EXTRAS in the script, then run it again.',
        '-->',
        '<ResourceDictionary xmlns="https://github.com/avaloniaui"',
        '                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">',
    ]
    lines += [f'  <StreamGeometry x:Key="{key}">{geometry}</StreamGeometry>' for key, geometry in entries]
    lines.append('</ResourceDictionary>')
    return '\n'.join(lines) + '\n'


def generate() -> str:
    if not PACKAGE_DIR.is_dir():
        raise SystemExit(f'{PACKAGE_DIR} not found; run "npm ci" in webui/ first')
    version = json.loads((PACKAGE_DIR / 'package.json').read_text(encoding='utf-8'))['version']
    webui = read_webui_icons(ICONS_TS.read_text(encoding='utf-8'))
    entries = []
    for key, file, style in build_icon_list(webui):
        svg_file = PACKAGE_DIR / 'icons' / f'{file}_20_{style}.svg'
        if not svg_file.is_file():
            raise SystemExit(f'{svg_file.name} not found in @fluentui/svg-icons {version}')
        entries.append((key, to_avalonia_geometry(svg_path_data(svg_file.read_text(encoding='utf-8'), svg_file.name))))
    return render(version, entries)


def selftest() -> None:
    assert tokenize_path('M9 2.39a1.5 1.5 0 0 1 2 0l5.5 4.94c.32.28.5.69.5 1.12z') == [
        ('M', ['9', '2.39']), ('a', ['1.5', '1.5', '0', '0', '1', '2', '0']), ('l', ['5.5', '4.94']),
        ('c', ['.32', '.28', '.5', '.69', '.5', '1.12']), ('z', [])]
    # Packed arc flags, implicit lineto after moveto, and implicit command repetition.
    assert tokenize_path('m1 2 3 4a1 1 0 011.5 1.5H5 6Z') == [
        ('m', ['1', '2']), ('l', ['3', '4']), ('a', ['1', '1', '0', '0', '1', '1.5', '1.5']),
        ('H', ['5']), ('H', ['6']), ('Z', [])]
    assert tokenize_path('M0-.5L1e-3.25') == [('M', ['0', '-.5']), ('L', ['1e-3', '.25'])]
    assert to_avalonia_geometry('M1 1h2v2z') == 'F1 M1,1 h2 v2 z'
    for bad in ('L1 1', 'M1', 'M1 1 a1 1 0 2 0 1 1', 'M1 1 z 2 2', 'M1 1 B2 2'):
        try:
            tokenize_path(bad)
        except ValueError:
            continue
        raise AssertionError(f'accepted invalid path {bad!r}')
    sample = ("import ic_a from '@fluentui/svg-icons/icons/a_b_20_regular.svg?raw'\n"
              "import ic_aF from '@fluentui/svg-icons/icons/a_b_20_filled.svg?raw'\n"
              'const regular = {\n  a_b: ic_a,\n}\n'
              'const filled: Partial<Record<IconName, string>> = {\n  a_b: ic_aF,\n}\n')
    assert read_webui_icons(sample) == {'regular': [('a_b', 'a_b')], 'filled': [('a_b', 'a_b')]}
    print('selftest passed')


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument('--check', action='store_true', help='fail if the committed file is out of date')
    parser.add_argument('--selftest', action='store_true', help='run the parser self-test')
    args = parser.parse_args()
    if args.selftest:
        selftest()
        return 0

    content = generate()
    current = OUTPUT.read_text(encoding='utf-8') if OUTPUT.is_file() else None
    if args.check:
        if current != content:
            print(f'{OUTPUT.relative_to(REPO_ROOT)} is out of date; run scripts/gen-client-icons.py', file=sys.stderr)
            return 1
        print(f'{OUTPUT.relative_to(REPO_ROOT)} is up to date')
        return 0
    if current != content:
        OUTPUT.write_text(content, encoding='utf-8', newline='\n')
    print(f'{OUTPUT.relative_to(REPO_ROOT)}: {content.count("<StreamGeometry")} icons')
    return 0


if __name__ == '__main__':
    sys.exit(main())
