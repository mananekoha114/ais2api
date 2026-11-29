#!/bin/sh
# Copyright (c) 2026 Mana Nekoha (mananekoha114)
# SPDX-License-Identifier: MPL-2.0
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.
set -eu

SELF="$0"
if command -v readlink >/dev/null 2>&1; then
    RESOLVED=$(readlink -f "$SELF" 2>/dev/null || printf '%s' "$SELF")
else
    RESOLVED="$SELF"
fi
HERE=$(CDPATH= cd -- "$(dirname -- "$RESOLVED")" && pwd)

has_libicu() {
    if command -v ldconfig >/dev/null 2>&1; then
        if ldconfig -p 2>/dev/null | grep -q 'libicuuc\.so\.'; then
            return 0
        fi
    fi
    for dir in \
        /usr/lib \
        /usr/lib64 \
        /lib \
        /lib64 \
        /usr/lib/x86_64-linux-gnu \
        /usr/lib/aarch64-linux-gnu \
        /lib/x86_64-linux-gnu \
        /lib/aarch64-linux-gnu; do
        for candidate in "$dir"/libicuuc.so.*; do
            if [ -e "$candidate" ]; then
                return 0
            fi
        done
    done
    return 1
}

if [ -z "${DOTNET_SYSTEM_GLOBALIZATION_INVARIANT+x}" ]; then
    if ! has_libicu; then
        export DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1
    fi
fi

exec "$HERE/ais2api-client" "$@"
