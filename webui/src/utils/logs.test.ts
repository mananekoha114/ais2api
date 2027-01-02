// Copyright (c) 2026 ais2api contributors
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
import { describe, expect, it } from 'vitest'
import { buildLogQuery } from '../api/logs'
import {
  EVENT_LABELS,
  effectiveLevel,
  eventCategory,
  eventLabel,
  exportJournalJsonl,
  exportRawLog,
  formatSourceOption,
  isRoutineHttpRequest,
  journalTone,
  redactJournalRecords,
  redactRawLines,
  summarizeJournal,
  visibleRawSources,
} from './logs'

describe('log query builder', () => {
  it('enforces tail and explicit cursor mutual exclusion for journal and raw sources', () => {
    expect(buildLogQuery({ cursor: '0', tail: 500, limit: 500 })).toEqual({
      source: undefined,
      cursor: undefined,
      limit: 500,
      tail: 500,
      tail_bytes: undefined,
      min_level: undefined,
      events: undefined,
      request_id: undefined,
      account_id: undefined,
      q: undefined,
    })

    expect(buildLogQuery({ cursor: '4096', tail: 500, limit: 500 })).toMatchObject({
      cursor: '4096',
      tail: undefined,
    })

    expect(buildLogQuery({ source: 'service', tail_bytes: 262144, limit: 500 })).toMatchObject({
      source: 'service',
      cursor: undefined,
      tail: undefined,
      tail_bytes: 262144,
    })

    expect(
      buildLogQuery({
        min_level: 'warn',
        events: ['generation', 'generation_attempt_failed'],
        request_id: 'req_demo_1',
        account_id: 'acc_demo_1',
        q: 'timeout',
        limit: 500,
      }),
    ).toMatchObject({
      min_level: 'warn',
      events: 'generation,generation_attempt_failed',
      request_id: 'req_demo_1',
      account_id: 'acc_demo_1',
      q: 'timeout',
      limit: 500,
    })
  })
})

describe('level, tone, labels, and categories', () => {
  it('prefers explicit record.level and fixes legacy generation error/cancelled tones and labels', () => {
    expect(effectiveLevel({ event: 'custom', level: 'error' })).toBe('error')
    expect(journalTone({ event: 'custom', level: 'error' })).toBe('critical')
    expect(journalTone({ event: 'custom', level: 'warn' })).toBe('caution')
    expect(journalTone({ event: 'custom', level: 'info' })).toBe('')
    expect(journalTone({ event: 'custom', level: 'debug' })).toBe('')

    // Legacy generation records without explicit level
    const failedGen = { event: 'generation', error: 'upstream_timeout' }
    expect(journalTone(failedGen)).toBe('critical')
    expect(eventLabel(failedGen)).toBe('生成失败')

    const cancelledGen = { event: 'generation', error: 'cancelled' }
    expect(journalTone(cancelledGen)).toBe('caution')
    expect(eventLabel(cancelledGen)).toBe('生成已取消')

    const okGen = { event: 'generation', error: '' }
    expect(journalTone(okGen)).toBe('')
    expect(eventLabel(okGen)).toBe('生成完成')

    // Explicit level on generation
    expect(journalTone({ event: 'generation', level: 'error', error: 'rate_limited' })).toBe('critical')
    expect(eventLabel({ event: 'generation', level: 'error', error: 'rate_limited' })).toBe('生成失败')
  })

  it('covers all gateway events with Chinese labels and categories', () => {
    const expectedEvents = [
      'generation_attempt_failed',
      'generation_stream_terminal',
      'generation_continuation',
      'generation_continuation_retry',
      'output_budget_exceeded',
      'upstream_congestion',
      'upstream_retry',
      'cooldown_probe',
      'tier_skip',
      'template_refresh',
      'backend_switch',
      'upstream_fields_ignored',
      'anthropic_parts_dropped',
      'browser_recycled',
      'browser_idle_released',
      'admin_password_changed',
      'model_discovery_scheduled',
      'model_discovery_not_scheduled',
      'request_history_error',
      'journal_rotated',
      'debug_logging_changed',
      'spidermonkey_vm',
      'spidermonkey_vm_refresh_timeout',
      'spidermonkey_redirect',
      'spidermonkey_interpreter',
      'spidermonkey_identity',
      'camoufox_identity',
      'camoufox_properties_dropped',
      'backend_migrated',
    ]
    for (const event of expectedEvents) {
      expect(EVENT_LABELS[event], `missing label for ${event}`).toBeTruthy()
    }
    expect(Object.keys(EVENT_LABELS).length).toBeGreaterThanOrEqual(40)

    expect(eventCategory('generation_attempt_failed')).toBe('generation')
    expect(eventCategory('upstream_congestion')).toBe('generation')
    expect(eventCategory('account_failure')).toBe('accounts')
    expect(eventCategory('cooldown_probe')).toBe('accounts')
    expect(eventCategory('spidermonkey_vm')).toBe('backend')
    expect(eventCategory('camoufox_identity')).toBe('backend')
    expect(eventCategory('http_request')).toBe('system')
    expect(eventCategory('journal_rotated')).toBe('system')
    expect(eventCategory('debug_logging_changed')).toBe('system')
    expect(eventLabel({ event: 'debug_logging_changed', active: true, duration_seconds: 600, reason: 'manual' })).toBe('调试日志已开启')
    expect(eventLabel({ event: 'debug_logging_changed', active: false, reason: 'expired' })).toBe('调试日志已关闭')
  })

  it('identifies routine http_request entries accurately while preserving management write audits', () => {
    // Legacy missing-method and read-only <400 are routine
    expect(isRoutineHttpRequest({ event: 'http_request', status: 200 })).toBe(true)
    expect(isRoutineHttpRequest({ event: 'http_request', method: 'GET', route: '/api/admin/v1/status', status: 200 })).toBe(true)
    expect(isRoutineHttpRequest({ event: 'http_request', method: 'HEAD', route: '/health', status: 200 })).toBe(true)
    expect(isRoutineHttpRequest({ event: 'http_request', method: 'OPTIONS', route: '/api/admin/v1/config', status: 204 })).toBe(true)
    expect(isRoutineHttpRequest({ event: 'http_request', status: 304 })).toBe(true)

    // Data-plane api / /v1* <400 are routine (already covered by generation)
    expect(isRoutineHttpRequest({ event: 'http_request', method: 'POST', category: 'api', route: '/v1/chat/completions', status: 200 })).toBe(true)
    expect(isRoutineHttpRequest({ event: 'http_request', method: 'POST', route: '/v1beta/models', status: 200 })).toBe(true)

    // Management write audits (<400) must stay visible
    expect(isRoutineHttpRequest({ event: 'http_request', method: 'POST', category: 'admin', route: '/api/admin/v1/accounts', status: 200 })).toBe(false)
    expect(isRoutineHttpRequest({ event: 'http_request', method: 'PATCH', category: 'admin', route: '/api/admin/v1/config', status: 200 })).toBe(false)
    expect(isRoutineHttpRequest({ event: 'http_request', method: 'PUT', route: '/api/admin/v1/config', status: 200 })).toBe(false)
    expect(isRoutineHttpRequest({ event: 'http_request', method: 'DELETE', route: '/api/admin/v1/keys/:id', status: 204 })).toBe(false)

    // Errors and non-http events are never routine
    expect(isRoutineHttpRequest({ event: 'http_request', status: 400 })).toBe(false)
    expect(isRoutineHttpRequest({ event: 'http_request', status: 500 })).toBe(false)
    expect(isRoutineHttpRequest({ event: 'http_request', status: 200, error: 'aborted' })).toBe(false)
    expect(isRoutineHttpRequest({ event: 'generation', status: 200 })).toBe(false)
  })
})

describe('human-readable summaries and source formatting', () => {
  it('formats concise per-event summaries for generation, failures, and cooldowns', () => {
    const genSummary = summarizeJournal({
      event: 'generation',
      model: 'gemini-3.1-flash-lite',
      backend: 'spidermonkey',
      endpoint: 'messages',
      stream: true,
      ttft_ms: 420,
      elapsed_ms: 2350,
      input_tokens: 120,
      output_tokens: 45,
      thought_tokens: 18,
      finish_reason: 'STOP',
    })
    expect(genSummary).toContain('gemini-3.1-flash-lite')
    expect(genSummary).toContain('SpiderMonkey')
    expect(genSummary).toContain('Messages 流式')
    expect(genSummary).toContain('首字 420ms')
    expect(genSummary).toContain('总计 2.35s')
    expect(genSummary).toContain('输入 120 / 输出 45 / 思考 18')
    expect(genSummary).toContain('STOP')

    const attemptFail = summarizeJournal({
      event: 'generation_attempt_failed',
      attempt: 2,
      round: 1,
      model: 'gemini-3.1-flash-lite',
      backend: 'camoufox',
      code: 'upstream_503',
      upstream_status: 503,
      rpc_code: 14,
      action: 'switch_account',
      elapsed_ms: 1500,
    })
    expect(attemptFail).toContain('第 2 次')
    expect(attemptFail).toContain('Camoufox')
    expect(attemptFail).toContain('upstream_503')
    expect(attemptFail).toContain('上游 503')
    expect(attemptFail).toContain('RPC 14')
    expect(attemptFail).toContain('决策 切换账号')

    const accFail = summarizeJournal({
      event: 'account_failure',
      account_id: 'acc_demo_1',
      kind: 'rate_limit',
      model: 'gemini-3.1-flash-lite',
      cooldown_seconds: 180,
    })
    expect(accFail).toContain('acc_demo_1')
    expect(accFail).toContain('冷却 3 分 0 秒')

    // Gateway exact field shapes: generation_ms + normalize_ms, string probed, exact actions, from_backend/to_backend, redirect to, congestion reverted_accounts/window_seconds
    const genFromParts = summarizeJournal({
      event: 'generation',
      model: 'gemini-3.1-flash-lite',
      generation_ms: 1200,
      normalize_ms: 50,
    })
    expect(genFromParts).toContain('总计 1.25s')

    const probedAttempt = summarizeJournal({
      event: 'generation_attempt',
      attempt: 1,
      model: 'gemini-3.1-flash-lite',
      backend: 'spidermonkey',
      account_id: 'acc_demo_1',
      probed: 'rate_limit_model',
    })
    expect(probedAttempt).toContain('探针 rate_limit_model')

    const coolSwitchFail = summarizeJournal({
      event: 'generation_attempt_failed',
      attempt: 1,
      code: 'rate_limit',
      action: 'cool_and_switch',
    })
    expect(coolSwitchFail).toContain('决策 冷却并切换账号')

    const backendSw = summarizeJournal({
      event: 'backend_switch',
      from_backend: 'spidermonkey',
      to_backend: 'camoufox',
      account_id: 'acc_demo_1',
    })
    expect(backendSw).toContain('SpiderMonkey → Camoufox')

    const redirect = summarizeJournal({
      event: 'spidermonkey_redirect',
      status: 302,
      to: 'aistudio.google.com/app',
    })
    expect(redirect).toContain('HTTP 302')
    expect(redirect).toContain('aistudio.google.com/app')

    const dbgOn = summarizeJournal({
      event: 'debug_logging_changed',
      active: true,
      duration_seconds: 600,
      reason: 'manual',
    })
    expect(dbgOn).toContain('已开启限时调试日志')
    expect(dbgOn).toContain('时长 10 分钟')
    expect(dbgOn).toContain('手动操作')

    const dbgExpired = summarizeJournal({
      event: 'debug_logging_changed',
      active: false,
      reason: 'expired',
    })
    expect(dbgExpired).toContain('已关闭限时调试日志')
    expect(dbgExpired).toContain('到期自动关闭')

    const congestion = summarizeJournal({
      event: 'upstream_congestion',
      model: 'gemini-3.1-flash-lite',
      reverted_accounts: 3,
      window_seconds: 60,
    })
    expect(congestion).toContain('恢复 3 个账号')
    expect(congestion).toContain('窗口 1 分 0 秒')
  })

  it('filters duplicate raw_journal sources and formats modified time and size', () => {
    const filtered = visibleRawSources([
      { id: 'management', bytes: 1024, kind: 'raw_journal', modified: 1700000000 },
      { id: 'service', bytes: 2048, kind: 'service', modified: 1700000100 },
      { id: 'browser-1', bytes: 4096, kind: 'browser', modified: 1700000200 },
    ])
    expect(filtered.map((s) => s.id)).toEqual(['service', 'browser-1'])

    // Legacy gateway without `kind` still hides duplicate `management`
    expect(visibleRawSources([{ id: 'management', bytes: 500 }, { id: 'service', bytes: 200 }]).map((s) => s.id)).toEqual(['service'])

    const label = formatSourceOption({ id: 'service', bytes: 2048, kind: 'service', modified: 1700000000 }, 1700000120)
    expect(label).toContain('服务 stderr（service）')
    expect(label).toContain('2.00 KiB')
    expect(label).toContain('2 分钟前')
  })
})

describe('redacted export', () => {
  it('deterministically anonymizes account_id and request_id and redacts secrets while keeping token counts', () => {
    const records = [
      {
        event: 'generation',
        request_id: 'req_alpha',
        account_id: 'acc_secret_one',
        input_tokens: 100,
        output_tokens: 50,
        thought_tokens: 10,
        email: 'alice@example.com',
        detail: 'SAPISID=fake_cookie_val; user path C:\\Users\\Alice Smith\\AppData\\ais2api',
      },
      {
        event: 'generation_attempt_failed',
        request_id: 'req_alpha',
        account_id: 'acc_secret_two',
        note: 'retry after acc_secret_one failed at /home/alice/ais2api/data',
      },
    ]

    const redacted = redactJournalRecords(records)
    expect(redacted[0]).toMatchObject({
      request_id: 'r1',
      account_id: 'account-1',
      input_tokens: 100,
      output_tokens: 50,
      thought_tokens: 10,
      email: '[redacted-email]',
    })
    expect(String(redacted[0].detail)).not.toContain('fake_cookie_val')
    expect(String(redacted[0].detail)).not.toContain('Alice Smith')
    expect(String(redacted[0].detail)).toContain('<USER_HOME>\\AppData\\ais2api')

    expect(redacted[1]).toMatchObject({
      request_id: 'r1',
      account_id: 'account-2',
    })
    expect(String(redacted[1].note)).toContain('account-1')
    expect(String(redacted[1].note)).toContain('<USER_HOME>/ais2api/data')
    expect(String(redacted[1].note)).not.toContain('acc_secret_one')
    expect(String(redacted[1].note)).not.toContain('/home/alice')

    const jsonl = exportJournalJsonl(records, true)
    expect(jsonl).not.toContain('acc_secret_one')
    expect(jsonl).not.toContain('alice@example.com')
    expect(jsonl).toContain('"account-1"')
    expect(jsonl).toContain('"r1"')
  })

  it('redacts emails, cookies, bearer tokens, account IDs, and Windows/POSIX paths in raw logs', () => {
    const raw = [
      '2026-12-08 info account acc_abc123 email bob@example.com',
      'Authorization: Bearer secret_token_123456',
      'set __Secure-1PSID=very_secret_cookie_value; path=/',
      'loaded C:\\Users\\Bob\\config.json and /Users/bob/Library/ais2api and /home/bob/.config',
    ]
    const out = redactRawLines(raw)
    expect(out[0]).toBe('2026-12-08 info account account-1 email [redacted-email]')
    expect(out[1]).toBe('Authorization: [redacted]')
    expect(out[2]).toBe('set __Secure-1PSID=[redacted]; path=/')
    expect(out[3]).toBe('loaded <USER_HOME>\\config.json and <USER_HOME>/Library/ais2api and <USER_HOME>/.config')

    const exported = exportRawLog(raw, true)
    expect(exported).not.toContain('bob@example.com')
    expect(exported).not.toContain('very_secret_cookie_value')
    expect(exported).not.toContain('acc_abc123')
  })

  it('redacts API/cookie/proxy headers, proxy URL credentials, query secrets, SAPISIDHASH, and sensitive arrays', () => {
    const raw = [
      'x-api-key: synthetic-api-key-value',
      'X-Goog-Api-Key: synthetic-goog-key-value',
      'X-Cookie-Import-Key: synthetic-import-key',
      'Proxy-Authorization: Basic dXNlcjpwYXNz',
      'dialing http://alice:s3cr3t@proxy.example.com:8080 and https://u:p@127.0.0.1:8443',
      'socks5://user1:pass1@10.0.0.1:1080 and socks5h://user2:pass2@proxy.local:1080 and http://127.0.0.1:7890',
      'GET https://example.com/v1/models?key=my_secret_key&api_key=second_secret&token=tok_val&access_token=acc_tok&alt=sse',
      'auth SAPISIDHASH 1700000000_abcdef0123456789 SAPISID1PHASH 1700000000_1111aaaa_u SAPISID3PHASH=1700000000_2222bbbb',
    ]
    const out = redactRawLines(raw)
    expect(out[0]).toBe('x-api-key: [redacted]')
    expect(out[1]).toBe('X-Goog-Api-Key: [redacted]')
    expect(out[2]).toBe('X-Cookie-Import-Key: [redacted]')
    expect(out[3]).toBe('Proxy-Authorization: [redacted]')
    expect(out[4]).toBe('dialing http://[redacted]@proxy.example.com:8080 and https://[redacted]@127.0.0.1:8443')
    expect(out[5]).toBe('socks5://[redacted]@10.0.0.1:1080 and socks5h://[redacted]@proxy.local:1080 and http://127.0.0.1:7890')
    expect(out[6]).toBe('GET https://example.com/v1/models?key=[redacted]&api_key=[redacted]&token=[redacted]&access_token=[redacted]&alt=sse')
    expect(out[7]).toBe('auth SAPISIDHASH [redacted] SAPISID1PHASH [redacted] SAPISID3PHASH=[redacted]')

    const redactedRecords = redactJournalRecords([
      {
        event: 'debug_dump',
        'x-api-key': 'raw-x-api-key',
        'x-goog-api-key': 'raw-goog-key',
        'X-Cookie-Import-Key': 'raw-cookie-import-key',
        'Proxy-Authorization': 'Basic c2VjcmV0',
        cookies: ['raw-cookie-1', 'raw-cookie-2'],
        api_keys: ['raw-key-a', { label: 'primary', value: 'raw-key-b' }],
        proxy: 'http://bob:pass@proxy.example.com:8080',
        url: 'https://example.com/v1?key=secret_q&alt=sse',
        input_tokens: 42,
      },
    ])

    expect(redactedRecords[0]).toEqual({
      event: 'debug_dump',
      'x-api-key': '[redacted]',
      'x-goog-api-key': '[redacted]',
      'X-Cookie-Import-Key': '[redacted]',
      'Proxy-Authorization': '[redacted]',
      cookies: ['[redacted]', '[redacted]'],
      api_keys: ['[redacted]', { label: '[redacted]', value: '[redacted]' }],
      proxy: 'http://[redacted]@proxy.example.com:8080',
      url: 'https://example.com/v1?key=[redacted]&alt=sse',
      input_tokens: 42,
    })
  })
})
