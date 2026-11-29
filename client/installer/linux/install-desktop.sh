#!/bin/sh
# Copyright (c) 2026 Mana Nekoha (mananekoha114)
# SPDX-License-Identifier: MPL-2.0
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.
set -eu

HERE=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
XDG_DATA_HOME="${XDG_DATA_HOME:-$HOME/.local/share}"
APPS_DIR="$XDG_DATA_HOME/applications"
ICONS_DIR="$XDG_DATA_HOME/icons/hicolor"
DESKTOP_DST="$APPS_DIR/ais2api-client.desktop"

if [ "${1:-}" = "--uninstall" ]; then
    rm -f "$DESKTOP_DST"
    for size in 16 24 32 48 64 128 256; do
        rm -f "$ICONS_DIR/${size}x${size}/apps/ais2api-client.png"
    done
    if command -v update-desktop-database >/dev/null 2>&1; then
        update-desktop-database "$APPS_DIR" >/dev/null 2>&1 || true
    fi
    printf '%s\n' "Removed user desktop entry and icons for ais2api Client."
    exit 0
fi

LAUNCHER="$HERE/ais2api-client-launch.sh"
if [ ! -x "$LAUNCHER" ]; then
    chmod +x "$LAUNCHER" 2>/dev/null || true
fi

mkdir -p "$APPS_DIR"
for size in 16 24 32 48 64 128 256; do
    SRC_ICON="$HERE/share/icons/hicolor/${size}x${size}/apps/ais2api-client.png"
    if [ -f "$SRC_ICON" ]; then
        mkdir -p "$ICONS_DIR/${size}x${size}/apps"
        cp "$SRC_ICON" "$ICONS_DIR/${size}x${size}/apps/ais2api-client.png"
    fi
done

# Escape desktop Exec field quoting for paths containing spaces.
ESCAPED_LAUNCHER=$(printf '%s' "$LAUNCHER" | sed 's/\\/\\\\/g; s/"/\\"/g')
cat > "$DESKTOP_DST" <<EOF
[Desktop Entry]
Type=Application
Name=ais2api Client
GenericName=AI Studio Gateway Client
Comment=Cross-platform console and local gateway for ais2api
Exec="$ESCAPED_LAUNCHER" %U
Icon=ais2api-client
Terminal=false
Categories=Network;Development;Utility;
StartupWMClass=ais2api-client
Keywords=ais2api;gemini;openai;gateway;proxy;
EOF

if command -v update-desktop-database >/dev/null 2>&1; then
    update-desktop-database "$APPS_DIR" >/dev/null 2>&1 || true
fi
if command -v gtk-update-icon-cache >/dev/null 2>&1 && [ -f "$ICONS_DIR/index.theme" ]; then
    gtk-update-icon-cache -q -t -f "$ICONS_DIR" >/dev/null 2>&1 || true
fi

printf '%s\n' "Installed desktop entry: $DESKTOP_DST"
