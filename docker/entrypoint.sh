#!/bin/sh
# Copyright (c) 2026 ais2api contributors
# SPDX-License-Identifier: MPL-2.0
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.

# Container entrypoint: repair data volume ownership when started as root,
# immediately drop privileges to the fixed non-root account (10001:10001) via
# setpriv, initialize the first configuration, optionally install runtimes,
# and exec the foreground service or requested command so Docker forwards
# signals directly to it.
set -eu

bin=${AIS2API_BIN:-/app/bin/ais2api}
data=${AIS2API_DATA_DIR:-/data}
config=${AIS2API_CONFIG_FILE:-"$data/config.json"}
bind=${AIS2API_BIND:-0.0.0.0}
port=${AIS2API_PORT:-18451}
browser=${AIS2API_BROWSER_EXECUTABLE:-}
skip_setup=${AIS2API_SKIP_SETUP:-}
setup_backend=${AIS2API_SETUP_BACKEND:-}

app_uid=10001
app_gid=10001
app_home=/home/ais2api

is_root=0
if [ "$(id -u)" -eq 0 ]; then
    is_root=1
fi

is_truthy() {
    case "$1" in
        1|[Tt][Rr][Uu][Ee]|[Yy][Ee][Ss]|[Oo][Nn]) return 0 ;;
        *) return 1 ;;
    esac
}

fix_dir_ownership() {
    target_dir=$1
    mkdir -p "$target_dir"
    find "$target_dir" \( ! -uid "$app_uid" -o ! -gid "$app_gid" \) \
        -exec chown -h "$app_uid:$app_gid" {} +
}

prepare_data_dirs() {
    if [ "$is_root" -ne 1 ]; then
        return 0
    fi
    fix_dir_ownership "$data"
    config_dir=$(dirname "$config")
    if [ "$config_dir" != "$data" ]; then
        fix_dir_ownership "$config_dir"
    fi
}

run_as_app() {
    if [ "$is_root" -eq 1 ]; then
        setpriv --reuid="$app_uid" --regid="$app_gid" --clear-groups --inh-caps=-all \
            env HOME="$app_home" "$@"
    else
        "$@"
    fi
}

exec_as_app() {
    if [ "$is_root" -eq 1 ]; then
        exec setpriv --reuid="$app_uid" --regid="$app_gid" --clear-groups --inh-caps=-all \
            env HOME="$app_home" "$@"
    else
        exec "$@"
    fi
}

validate_setup_backend() {
    case "$setup_backend" in
        ""|camoufox|spidermonkey) ;;
        *)
            echo "ais2api: invalid AIS2API_SETUP_BACKEND \"$setup_backend\" (expected camoufox or spidermonkey)" >&2
            exit 1
            ;;
    esac
}

has_config=0
scan_config_args() {
    has_config=0
    expect_config=0
    for arg in "$@"; do
        if [ "$expect_config" -eq 1 ]; then
            config=$arg
            has_config=1
            expect_config=0
            continue
        fi
        case "$arg" in
            --config)
                has_config=1
                expect_config=1
                ;;
            --config=*)
                config=${arg#--config=}
                has_config=1
                ;;
        esac
    done
}

prepare_runtime() {
    validate_setup_backend
    prepare_data_dirs

    if [ ! -f "$config" ]; then
        # Published ports can reach the service with a private source address
        # (Docker Desktop, rootless Docker, docker-proxy), which the gateway treats
        # as a local network peer. Never start with the public default password:
        # unless AIS2API_ADMIN_KEY is set, init stores a random one instead.
        generated=
        if [ -z "${AIS2API_ADMIN_KEY+set}" ]; then
            generated=$(od -An -N24 -tx1 /dev/urandom | tr -d ' \n')
            AIS2API_ADMIN_KEY=$generated
            export AIS2API_ADMIN_KEY
        fi
        if [ -n "$browser" ]; then
            initialized=$(run_as_app "$bin" init \
                --config "$config" \
                --data-dir "$data" \
                --bind "$bind" \
                --port "$port" \
                --browser "$browser")
        else
            initialized=$(run_as_app "$bin" init \
                --config "$config" \
                --data-dir "$data" \
                --bind "$bind" \
                --port "$port")
        fi
        if [ -n "$generated" ]; then
            # The key now lives in the config file; serve must read it from there.
            unset AIS2API_ADMIN_KEY
            echo "ais2api: generated management password: $generated" >&2
            echo "ais2api: it is stored as \"admin_key\" in $config; change it after the first sign-in." >&2
        fi
        case "$initialized" in
            *'"api_key_configured":false'*)
                echo "ais2api: set \"api_key\" in $config before using generation endpoints." >&2
                ;;
        esac
        case "$initialized" in
            *'"admin_password_default":true'*)
                echo "ais2api: the management password is still \"admin\"; change it on first sign-in or set AIS2API_ADMIN_KEY." >&2
                ;;
        esac
    fi

    if is_truthy "$skip_setup"; then
        return 0
    fi

    # Camoufox and the fpgen model live in the data volume. Setup installs what the
    # configured backends need on the first start (~1.3 GB for Camoufox). A failure
    # leaves the service running, and not ready.
    doctor=$(run_as_app "$bin" doctor --config "$config" || true)
    case "$doctor" in
        *'"browser_exists":false'*)
            case "$doctor" in
                *'"camoufox":{'*|*'"spidermonkey":{'*)
                    if [ "$setup_backend" = "spidermonkey" ]; then
                        echo "ais2api: installing fpgen model into $data/runtime" >&2
                    else
                        echo "ais2api: installing Camoufox and fpgen model into $data/runtime" >&2
                    fi
                    if [ -n "$setup_backend" ]; then
                        if ! run_as_app "$bin" setup --yes --backend "$setup_backend" --config "$config" >&2; then
                            echo "ais2api: setup failed; run \"ais2api setup --yes\" in the container to retry." >&2
                        fi
                    else
                        if ! run_as_app "$bin" setup --yes --config "$config" >&2; then
                            echo "ais2api: setup failed; run \"ais2api setup --yes\" in the container to retry." >&2
                        fi
                    fi
                    ;;
            esac
            ;;
    esac
}

if [ "$#" -eq 0 ]; then
    prepare_runtime
    exec_as_app "$bin" serve --config "$config"
fi

case "$1" in
    serve)
        shift
        scan_config_args "$@"
        prepare_runtime
        if [ "$has_config" -eq 1 ]; then
            exec_as_app "$bin" serve "$@"
        elif [ "$#" -eq 0 ]; then
            exec_as_app "$bin" serve --config "$config"
        else
            exec_as_app "$bin" serve --config "$config" "$@"
        fi
        ;;
    -h|--help|version|help)
        exec_as_app "$bin" "$@"
        ;;
    -*)
        scan_config_args "$@"
        prepare_runtime
        if [ "$has_config" -eq 1 ]; then
            exec_as_app "$bin" serve "$@"
        else
            exec_as_app "$bin" serve --config "$config" "$@"
        fi
        ;;
    init|start|stop|status|setup|doctor|browser|accounts|keys|stats|diagnostics|config|models|operations)
        prepare_data_dirs
        exec_as_app "$bin" "$@"
        ;;
    *)
        exec_as_app "$@"
        ;;
esac
