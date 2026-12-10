#!/usr/bin/env python3
# Copyright (c) 2026 ais2api contributors
# SPDX-License-Identifier: MPL-2.0
"""Repository-wide consistency checks for release versions and CMake doc installs."""
import json
from pathlib import Path
import re
import unittest
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parent.parent


def _read_cmake_version() -> str:
    text = (ROOT / "CMakeLists.txt").read_text(encoding="utf-8")
    match = re.search(r"project\s*\(\s*ais2api\s+VERSION\s+([0-9]+\.[0-9]+\.[0-9]+(?:[-+][A-Za-z0-9.-]+)?)", text)
    if not match:
        raise AssertionError("Could not find project(ais2api VERSION ...) in CMakeLists.txt")
    return match.group(1)


def _read_xml_element(path: Path, tag: str) -> str:
    root = ET.fromstring(path.read_text(encoding="utf-8"))
    for elem in root.iter():
        local_name = elem.tag.rsplit("}", 1)[-1]
        if local_name == tag and elem.text is not None:
            return elem.text.strip()
    raise AssertionError(f"Could not find <{tag}> in {path.relative_to(ROOT)}")


def _cmake_installed_doc_files() -> set[str]:
    lines = []
    for raw_line in (ROOT / "CMakeLists.txt").read_text(encoding="utf-8").splitlines():
        lines.append(raw_line.split("#", 1)[0])
    stripped = "\n".join(lines)
    installed: set[str] = set()
    for match in re.finditer(r"\binstall\s*\(\s*FILES\b([^)]*)\)", stripped, flags=re.MULTILINE):
        tokens = match.group(1).split()
        for token in tokens:
            if token == "DESTINATION":
                break
            cleaned = token.strip('"')
            if cleaned.startswith("docs/") and cleaned.endswith(".md"):
                installed.add(cleaned)
    return installed


class RepoConsistencyTests(unittest.TestCase):
    def test_manifest_versions_match_cmake(self):
        expected = _read_cmake_version()

        vcpkg = json.loads((ROOT / "vcpkg.json").read_text(encoding="utf-8"))
        self.assertEqual(vcpkg.get("version-string"), expected, "vcpkg.json version-string mismatch")

        webui_pkg = json.loads((ROOT / "webui" / "package.json").read_text(encoding="utf-8"))
        self.assertEqual(webui_pkg.get("version"), expected, "webui/package.json version mismatch")

        webui_lock = json.loads((ROOT / "webui" / "package-lock.json").read_text(encoding="utf-8"))
        self.assertEqual(webui_lock.get("version"), expected, "webui/package-lock.json root version mismatch")
        root_pkg = webui_lock.get("packages", {}).get("", {})
        self.assertEqual(
            root_pkg.get("version"),
            expected,
            'webui/package-lock.json packages[""].version mismatch',
        )

        client_props = ROOT / "client" / "Directory.Build.props"
        self.assertEqual(
            _read_xml_element(client_props, "Version"),
            expected,
            "client/Directory.Build.props <Version> mismatch",
        )

        android_csproj = (
            ROOT / "client" / "src" / "Ais2Api.Client.Android" / "Ais2Api.Client.Android.csproj"
        )
        display_version = _read_xml_element(android_csproj, "ApplicationDisplayVersion")
        self.assertIn(
            display_version,
            {"$(Version)", expected},
            "Android ApplicationDisplayVersion must inherit $(Version) or match CMakeLists.txt",
        )

    def test_client_sources_do_not_hardcode_client_version(self):
        hardcoded_version = re.compile(r'\b(?:DefaultClientVersion|ClientVersion)\s*=\s*"\d+\.\d+')

        acp_constants = (
            ROOT / "client" / "src" / "Ais2Api.Acp" / "Protocol" / "AcpProtocolConstants.cs"
        ).read_text(encoding="utf-8")
        self.assertIsNone(
            re.search(r"\bconst\s+string\s+DefaultClientVersion\b", acp_constants),
            "DefaultClientVersion must be derived from assembly metadata, not const",
        )
        self.assertIsNone(
            hardcoded_version.search(acp_constants),
            "AcpProtocolConstants.cs must not hardcode a DefaultClientVersion literal",
        )

        acp_envelopes = (
            ROOT / "client" / "src" / "Ais2Api.Acp" / "Models" / "AcpEnvelopes.cs"
        ).read_text(encoding="utf-8")
        self.assertIsNone(
            hardcoded_version.search(acp_envelopes),
            "AcpEnvelopes.cs must not hardcode a ClientVersion literal",
        )
        self.assertIn(
            "AcpProtocolConstants.DefaultClientVersion",
            acp_envelopes,
            "AcpEnvelopes.cs should default ClientVersion to AcpProtocolConstants.DefaultClientVersion",
        )

        desktop_program = (
            ROOT / "client" / "src" / "Ais2Api.Client.Desktop" / "Program.cs"
        ).read_text(encoding="utf-8")
        self.assertIsNone(
            hardcoded_version.search(desktop_program),
            "Program.cs must not hardcode a ClientVersion literal",
        )

    def test_public_docs_installed_by_cmake(self):
        docs_dir = ROOT / "docs"
        public_docs = {
            f"docs/{path.name}"
            for path in docs_dir.glob("*.md")
            if path.is_file()
        }
        installed_docs = _cmake_installed_doc_files()

        missing = sorted(public_docs - installed_docs)
        stale = sorted(installed_docs - public_docs)
        self.assertEqual(
            missing,
            [],
            f"Public docs missing from CMakeLists.txt install(FILES ...): {missing}",
        )
        self.assertEqual(
            stale,
            [],
            f"CMakeLists.txt installs non-existent docs: {stale}",
        )


if __name__ == "__main__":
    unittest.main()
