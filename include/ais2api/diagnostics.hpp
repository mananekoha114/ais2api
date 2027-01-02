// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#pragma once
#include "config.hpp"
#include "logs.hpp"

namespace ais2api {
// What a diagnostics report is built from. Each part may hold anything its
// source returns; the report copies only allowlisted fields.
struct DiagnosticsSources {
    json::object status;   // the service status; empty when it is not running
    json::object browser;  // the gateway's diagnostics; empty when not running
    json::object runtime;  // doctor()
    Config config;
    json::array accounts;  // Store::account_status(), with "backend" and "firefox_identity"
    json::object events;   // Store::backend_events()
    json::array journal;   // failure records, oldest first
    json::array timeline;  // journal records of any kind, oldest first
    json::object logs;     // log_sources()
    json::object proxy_pool; // ProxyPool::summary_json(); empty when offline
    json::object debug_logging; // live debug_logging snapshot; empty when offline
    std::string platform;  // runtime_platform()
};
// A report users can attach to a bug report: versions, runtime and browser
// state, counters, account states, recent failure events and a timeline of
// the latest events. It never holds cookies, emails, account names or ids,
// request content or ids, file paths, proxy hosts or credentials, keys,
// fingerprint seeds or hardware strings: fields are copied from an
// allowlist, accounts become "account-1", ... in account order, and requests
// become "r1", ... in the order the report first meets them.
json::object safe_report(const DiagnosticsSources &sources);
// The journal's latest records, oldest first: the last `failure_limit`
// failure records (account failures, session recoveries, browser and import
// failures, failed generations) and the last `timeline_limit` records of any
// kind. One pass over the journal.
struct JournalExcerpt {
    json::array failures;
    json::array timeline;
};
JournalExcerpt recent_journal_records(const logs::Journal &journal, std::size_t failure_limit = 50,
                                      std::size_t timeline_limit = 300);
json::array recent_failure_records(const logs::Journal &journal, std::size_t limit = 50);
} // namespace ais2api
