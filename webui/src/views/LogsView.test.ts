// Copyright (c) 2026 ais2api contributors
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createMemoryHistory, createRouter, type Router } from 'vue-router'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import LogsView from './LogsView.vue'
import type { LogBatch, ReadLogStreamOptions } from '../api/logs'

const backend = vi.hoisted(() => ({ get: vi.fn() }))
const streamMock = vi.hoisted(() => ({
  readLogStream: vi.fn(),
  readLogs: vi.fn(),
}))
const uiMock = vi.hoisted(() => ({ downloadFile: vi.fn() }))

vi.mock('../api/client', () => ({
  ApiError: class ApiError extends Error {
    constructor(message: string, readonly status: number, readonly reason = '') {
      super(message)
    }
  },
  api: backend,
  describeError: (error: Error) => error.message,
}))

vi.mock('../api/logs', async (importOriginal) => {
  const actual = await importOriginal<typeof import('../api/logs')>()
  return {
    ...actual,
    readLogStream: streamMock.readLogStream,
    readLogs: streamMock.readLogs,
  }
})

vi.mock('../stores/ui', () => ({
  downloadFile: uiMock.downloadFile,
}))

let wrapper: VueWrapper | undefined
let router: Router
let activeStreamOptions: ReadLogStreamOptions | null = null

async function mountLogs(url = '/logs') {
  router = createRouter({
    history: createMemoryHistory(),
    routes: [{ path: '/logs', name: 'logs', component: LogsView }],
  })
  await router.push(url)
  await router.isReady()
  wrapper = mount(LogsView, { global: { plugins: [router] } })
  await flushPromises()
  return wrapper
}

function flushRaf() {
  return new Promise<void>((resolve) => {
    setTimeout(resolve, 25)
  })
}

const sampleEntries = [
  {
    cursor: '10',
    record: {
      id: 'id-1',
      timestamp: 1765000001,
      event: 'http_request',
      level: 'info',
      method: 'GET',
      route: '/api/admin/v1/status',
      status: 200,
      elapsed_ms: 4,
    },
  },
  {
    cursor: '15',
    record: {
      id: 'id-1b',
      timestamp: 1765000001,
      event: 'http_request',
      level: 'info',
      category: 'admin',
      method: 'PATCH',
      route: '/api/admin/v1/config',
      status: 200,
      elapsed_ms: 8,
    },
  },
  {
    cursor: '20',
    record: {
      id: 'id-2',
      timestamp: 1765000002,
      event: 'generation',
      level: 'error',
      request_id: 'req_demo_1',
      account_id: 'acc_demo_1',
      model: 'gemini-3.1-flash-lite',
      backend: 'spidermonkey',
      error: 'upstream_timeout',
      http_status: 504,
      elapsed_ms: 3000,
    },
  },
  {
    cursor: '30',
    record: {
      id: 'id-3',
      timestamp: 1765000003,
      event: 'generation',
      request_id: 'req_demo_2',
      account_id: 'acc_demo_2',
      model: 'gemini-3.1-flash-lite',
      error: 'cancelled',
      elapsed_ms: 500,
    },
  },
  {
    cursor: '40',
    record: {
      id: 'id-4',
      timestamp: 1765000004,
      event: 'account_failure',
      level: 'warn',
      request_id: 'req_demo_1',
      account_id: 'acc_demo_1',
      kind: 'rate_limit',
      cooldown_seconds: 120,
    },
  },
  {
    cursor: '50',
    record: {
      id: 'id-5',
      timestamp: 1765000005,
      event: 'spidermonkey_vm',
      level: 'info',
      account_id: 'acc_demo_2',
      elapsed_ms: 45,
    },
  },
]

beforeEach(() => {
  activeStreamOptions = null
  uiMock.downloadFile.mockReset()
  backend.get.mockReset().mockImplementation((path: string) => {
    if (path === '/logs/sources') {
      return Promise.resolve({
        sources: [
          { id: 'management', bytes: 4096, kind: 'raw_journal', modified: 1765000000 },
          { id: 'service', bytes: 1024, kind: 'service', modified: 1765000010 },
          { id: 'browser-2026', bytes: 2048, kind: 'browser', modified: 1765000020 },
        ],
      })
    }
    return Promise.resolve({})
  })
  streamMock.readLogs.mockReset().mockResolvedValue({
    entries: [],
    next_cursor: '0',
    has_more: false,
  })
  streamMock.readLogStream.mockReset().mockImplementation((options: ReadLogStreamOptions) => {
    activeStreamOptions = options
    options.onOpen?.()
    if (!options.source) {
      const batch: LogBatch = {
        entries: sampleEntries,
        next_cursor: '50',
        has_more: false,
      }
      options.onBatch(batch, '50')
    } else {
      const batch: LogBatch = {
        source: options.source,
        next_cursor: '200',
        has_more: false,
        truncated_head: true,
        encoding: 'base64',
        data: btoa('2026-12-08 INFO started\n2026-12-08 ERROR failed for alice@example.com\n'),
      }
      options.onBatch(batch, '200')
    }
    return new Promise<string>((resolve) => {
      options.signal.addEventListener('abort', () => resolve('50'))
    })
  })
})

afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
})

describe('LogsView', () => {
  it('starts fresh journal with tail=500, hides raw_journal source, and applies level/category/http filters', async () => {
    const view = await mountLogs()
    await flushRaf()

    expect(activeStreamOptions?.tail).toBe(500)
    expect(activeStreamOptions?.source).toBeUndefined()

    // Duplicate raw_journal (`management`) is hidden from source dropdown
    const options = view.findAll('#log-source option').map((o) => o.element.getAttribute('value'))
    expect(options).toEqual(['', 'service', 'browser-2026'])

    // Routine GET http_request (<400) hidden by default, while admin PATCH write audit stays visible -> 5 visible rows
    expect(view.findAll('.line.journal')).toHaveLength(5)
    expect(view.text()).toContain('PATCH /api/admin/v1/config')
    expect(view.text()).not.toContain('GET /api/admin/v1/status')
    expect(view.text()).toContain('生成失败')
    expect(view.text()).toContain('生成已取消')
    expect(view.text()).toContain('警告 2 · 错误 1')

    // Filter to error only
    const errorPill = view.findAll('.level-pills button').find((b) => b.text().includes('仅错误'))!
    await errorPill.trigger('click')
    expect(view.findAll('.line.journal')).toHaveLength(1)
    expect(view.find('.line.journal').classes()).toContain('critical')

    // Reset level filter, filter by category '后端与浏览器'
    await view.findAll('.level-pills button')[0].trigger('click')
    const backendPill = view.findAll('.category-pills button').find((b) => b.text() === '后端与浏览器')!
    await backendPill.trigger('click')
    expect(view.findAll('.line.journal')).toHaveLength(1)
    expect(view.text()).toContain('spidermonkey_vm')

    // Reset category and disable hideRoutineHttp toggle to reveal routine GET 200 http_request
    await view.findAll('.category-pills button')[0].trigger('click')
    const httpToggle = view.find('.http-toggle input[type="checkbox"]')
    await httpToggle.setValue(false)
    expect(view.findAll('.line.journal')).toHaveLength(6)
  })

  it('supports one-click Trace Focus from expanded details, queries /logs with tail=500, shows routine HTTP for focused request, and clears focus', async () => {
    streamMock.readLogs.mockResolvedValueOnce({
      entries: [
        {
          cursor: '1',
          record: {
            id: 'id-old',
            timestamp: 1764999900,
            event: 'generation_attempt',
            level: 'info',
            request_id: 'req_demo_1',
            account_id: 'acc_demo_1',
            model: 'gemini-3.1-flash-lite',
            attempt: 1,
          },
        },
        {
          cursor: '2',
          record: {
            id: 'id-http-req',
            timestamp: 1764999901,
            event: 'http_request',
            level: 'info',
            category: 'api',
            method: 'POST',
            route: '/v1/chat/completions',
            status: 200,
            request_id: 'req_demo_1',
          },
        },
        sampleEntries[2], // duplicate cursor '20' should be deduplicated
      ],
      next_cursor: '20',
      has_more: false,
    })

    const view = await mountLogs()
    await flushRaf()

    // Click generation row (index 1, after admin PATCH http_request) for req_demo_1 / acc_demo_1
    await view.findAll('.line.journal')[1].trigger('click')
    const traceBtn = view.findAll('.detail-actions button').find((b) => b.text().includes('追踪此请求'))!
    await traceBtn.trigger('click')
    await flushPromises()

    expect(streamMock.readLogs).toHaveBeenCalledWith(
      expect.objectContaining({ request_id: 'req_demo_1', tail: 500 }),
    )
    expect(streamMock.readLogs.mock.calls[0][0].cursor).toBeUndefined()
    expect(streamMock.readLogs.mock.calls[0][0].limit).toBeUndefined()
    expect(view.find('.focus-banner').text()).toContain('req_demo_1')
    expect(router.currentRoute.value.query.request_id).toBe('req_demo_1')

    // Merged: id-old (cursor 1) + id-http-req (cursor 2, shown despite hideRoutineHttp) + id-2 (cursor 20, deduplicated) + id-4 (cursor 40) = 4 rows
    expect(view.findAll('.line.journal')).toHaveLength(4)

    // Clear focus returns to live buffer (5 rows)
    await view.find('.clear-focus').trigger('click')
    await flushPromises()
    expect(view.find('.focus-banner').exists()).toBe(false)
    expect(router.currentRoute.value.query.request_id).toBeUndefined()
    expect(view.findAll('.line.journal')).toHaveLength(5)
  })

  it('auto-applies Trace Focus from initial route query params', async () => {
    streamMock.readLogs.mockResolvedValueOnce({
      entries: [sampleEntries[4]],
      next_cursor: '40',
      has_more: false,
    })

    const view = await mountLogs('/logs?account_id=acc_demo_1')
    await flushRaf()

    expect(streamMock.readLogs).toHaveBeenCalledWith(
      expect.objectContaining({ account_id: 'acc_demo_1', tail: 500 }),
    )
    expect(view.find('.focus-banner').text()).toContain('acc_demo_1')
    expect(view.findAll('.line.journal')).toHaveLength(2) // id-4 from history + id-2 from stream
  })

  it('uses tail_bytes=262144 for raw sources with tailOnly and shows truncated notice', async () => {
    const view = await mountLogs()
    await flushRaf()

    await view.find('#log-source').setValue('service')
    await flushPromises()
    await flushRaf()

    expect(activeStreamOptions?.source).toBe('service')
    expect(activeStreamOptions?.tail_bytes).toBe(262144)
    expect(view.text()).toContain('已从日志末尾 256 KiB 开始读取')
    expect(view.findAll('.line.raw')).toHaveLength(2)
  })

  it('exports both redacted and raw JSONL logs', async () => {
    const view = await mountLogs()
    await flushRaf()

    const redactedBtn = view.findAll('button').find((b) => b.text().includes('脱敏导出'))!
    const rawBtn = view.findAll('button').find((b) => b.text().includes('原始导出'))!

    await redactedBtn.trigger('click')
    expect(uiMock.downloadFile).toHaveBeenCalledTimes(1)
    const [redactedName, redactedBody] = uiMock.downloadFile.mock.calls[0]
    expect(redactedName).toContain('-redacted-')
    expect(redactedBody).toContain('"account-1"')
    expect(redactedBody).toContain('"r1"')
    expect(redactedBody).not.toContain('acc_demo_1')
    expect(redactedBody).not.toContain('req_demo_1')

    await rawBtn.trigger('click')
    expect(uiMock.downloadFile).toHaveBeenCalledTimes(2)
    const [rawName, rawBody] = uiMock.downloadFile.mock.calls[1]
    expect(rawName).not.toContain('-redacted-')
    expect(rawBody).toContain('acc_demo_1')
    expect(rawBody).toContain('req_demo_1')
  })

  it('aborts loadSources on unmount and never starts an orphan SSE stream', async () => {
    let resolveSources!: (value: { sources: [] }) => void
    let capturedSignal: AbortSignal | undefined
    backend.get.mockReset().mockImplementation((path: string, options?: { signal?: AbortSignal }) => {
      if (path === '/logs/sources') {
        capturedSignal = options?.signal
        return new Promise((resolve) => {
          resolveSources = resolve
        })
      }
      return Promise.resolve({})
    })

    router = createRouter({
      history: createMemoryHistory(),
      routes: [{ path: '/logs', name: 'logs', component: LogsView }],
    })
    await router.push('/logs')
    await router.isReady()
    wrapper = mount(LogsView, { global: { plugins: [router] } })
    await flushPromises()

    expect(capturedSignal).toBeDefined()
    expect(capturedSignal?.aborted).toBe(false)
    expect(streamMock.readLogStream).not.toHaveBeenCalled()

    // Unmount while /logs/sources is still in flight
    wrapper.unmount()
    wrapper = undefined
    expect(capturedSignal?.aborted).toBe(true)

    // Even if the stale promise later resolves, no orphan SSE stream is started
    resolveSources({ sources: [] })
    await flushPromises()
    expect(streamMock.readLogStream).not.toHaveBeenCalled()
  })

  it('cleans up abort listeners across retry backoff sleeps in follow()', async () => {
    vi.useFakeTimers()
    let addCount = 0
    let removeCount = 0
    let attempts = 0
    streamMock.readLogStream.mockReset().mockImplementation((options: ReadLogStreamOptions) => {
      attempts++
      if (attempts === 1) {
        const origAdd = options.signal.addEventListener.bind(options.signal)
        const origRemove = options.signal.removeEventListener.bind(options.signal)
        vi.spyOn(options.signal, 'addEventListener').mockImplementation((...args: Parameters<AbortSignal['addEventListener']>) => {
          if (args[0] === 'abort') addCount++
          return origAdd(...args)
        })
        vi.spyOn(options.signal, 'removeEventListener').mockImplementation((...args: Parameters<AbortSignal['removeEventListener']>) => {
          if (args[0] === 'abort') removeCount++
          return origRemove(...args)
        })
      }
      if (attempts <= 3) return Promise.reject(new Error('temporary disconnect'))
      return new Promise<string>((resolve) => {
        options.signal.addEventListener('abort', () => resolve('50'), { once: true })
      })
    })

    try {
      await mountLogs()
      await vi.advanceTimersByTimeAsync(1000)
      await vi.advanceTimersByTimeAsync(2000)
      await vi.advanceTimersByTimeAsync(4000)
      expect(attempts).toBe(4)
      // Each completed backoff sleep removes its abort listener before the next attempt;
      // only the final active stream's own listener remains.
      expect(removeCount).toBeGreaterThanOrEqual(3)
      expect(addCount - removeCount).toBeLessThanOrEqual(1)
    } finally {
      wrapper?.unmount()
      wrapper = undefined
      vi.useRealTimers()
    }
  })

  it('supports keyboard Enter/Space expand with aria-expanded without interfering with child buttons', async () => {
    const view = await mountLogs()
    await flushRaf()

    const row = () => view.findAll('.line.journal')[1]
    expect(row().attributes('role')).toBe('button')
    expect(row().attributes('tabindex')).toBe('0')
    expect(row().attributes('aria-expanded')).toBe('false')
    expect(row().find('.detail-box').exists()).toBe(false)

    // Enter expands the journal row
    await row().trigger('keydown', { key: 'Enter' })
    expect(row().attributes('aria-expanded')).toBe('true')
    expect(row().find('.detail-box').exists()).toBe(true)

    // Keydowns on child action buttons inside .detail-box must not collapse the row
    const traceBtn = row().findAll('.detail-actions button').find((b) => b.text().includes('追踪此请求'))!
    const spaceEvt = new KeyboardEvent('keydown', { key: ' ', bubbles: true, cancelable: true })
    traceBtn.element.dispatchEvent(spaceEvt)
    await flushPromises()
    expect(row().attributes('aria-expanded')).toBe('true')
    expect(spaceEvt.defaultPrevented).toBe(false)

    const enterEvt = new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true })
    traceBtn.element.dispatchEvent(enterEvt)
    await flushPromises()
    expect(row().attributes('aria-expanded')).toBe('true')

    // Space directly on the row collapses it and prevents viewport page-scroll
    const rowSpaceEvt = new KeyboardEvent('keydown', { key: ' ', bubbles: true, cancelable: true })
    row().element.dispatchEvent(rowSpaceEvt)
    await flushPromises()
    expect(rowSpaceEvt.defaultPrevented).toBe(true)
    expect(row().attributes('aria-expanded')).toBe('false')
    expect(row().find('.detail-box').exists()).toBe(false)
  })

  it('keeps total and warn/error counts exact across 20k logical-head window and lazy compaction', async () => {
    let pushBatch!: (batch: LogBatch, next: string) => void
    streamMock.readLogStream.mockReset().mockImplementation((options: ReadLogStreamOptions) => {
      activeStreamOptions = options
      options.onOpen?.()
      pushBatch = options.onBatch
      return new Promise<string>((resolve) => {
        options.signal.addEventListener('abort', () => resolve('end'), { once: true })
      })
    })

    const view = await mountLogs()
    await flushRaf()

    const makeEntries = (start: number, count: number, level: 'info' | 'warn' | 'error') =>
      Array.from({ length: count }, (_, idx) => {
        const i = start + idx
        return {
          cursor: String(i + 1),
          record: {
            id: `id-${i}`,
            timestamp: 1765000000 + i,
            event: 'generation',
            level,
            model: 'gemini-3.1-flash-lite',
          },
        }
      })

    // Fill 20,000 entries: first 1,500 are 'error', next 500 are 'warn', rest 18,000 are 'info'
    pushBatch({ entries: makeEntries(0, 1500, 'error'), next_cursor: '1500', has_more: false }, '1500')
    pushBatch({ entries: makeEntries(1500, 500, 'warn'), next_cursor: '2000', has_more: false }, '2000')
    pushBatch({ entries: makeEntries(2000, 18000, 'info'), next_cursor: '20000', has_more: false }, '20000')
    await flushRaf()
    expect(view.find('.truncated').text()).toContain('仅显示最近 1500 条（共 20000 条匹配）')
    expect(view.find('.level-summary').text()).toBe('警告 500 · 错误 1500')

    // Push 500 more 'info' (< TRIM_SLACK=1024): logical head advances without compacting, evicting 500 errors
    pushBatch({ entries: makeEntries(20000, 500, 'info'), next_cursor: '20500', has_more: false }, '20500')
    await flushRaf()
    expect(view.find('.truncated').text()).toContain('仅显示最近 1500 条（共 20000 条匹配）')
    expect(view.find('.level-summary').text()).toBe('警告 500 · 错误 1000')

    // Push 1,200 more (200 'warn' + 1,000 'info'): crosses TRIM_SLACK=1024 and triggers compaction;
    // total evicted = 1,700 (all 1,500 initial errors + 200 initial warns -> 300 old warns + 200 new warns = 500 warns, 0 errors)
    pushBatch({ entries: makeEntries(20500, 200, 'warn'), next_cursor: '20700', has_more: false }, '20700')
    pushBatch({ entries: makeEntries(20700, 1000, 'info'), next_cursor: '21700', has_more: false }, '21700')
    await flushRaf()
    expect(view.find('.truncated').text()).toContain('仅显示最近 1500 条（共 20000 条匹配）')
    expect(view.find('.level-summary').text()).toBe('警告 500 · 错误 0')
  })

  it('debounces search input by 150ms, flushes immediately on clear, and clears timer on unmount', async () => {
    vi.useFakeTimers()
    try {
      const view = await mountLogs()
      await vi.advanceTimersByTimeAsync(25)

      expect(view.findAll('.line.journal')).toHaveLength(5)

      const input = view.find('input[type="search"]')
      await input.setValue('spidermonkey_vm')

      // Still unfiltered before 150ms elapses
      await vi.advanceTimersByTimeAsync(100)
      expect(view.findAll('.line.journal')).toHaveLength(5)

      // Applies right at 150ms
      await vi.advanceTimersByTimeAsync(50)
      expect(view.findAll('.line.journal')).toHaveLength(1)
      expect(view.text()).toContain('spidermonkey_vm')

      // Clearing search flushes immediately without waiting 150ms
      await input.setValue('')
      expect(view.findAll('.line.journal')).toHaveLength(5)

      // Unmounting with a pending debounce timer cleans up cleanly
      await input.setValue('req_demo_1')
      const clearTimeoutSpy = vi.spyOn(globalThis, 'clearTimeout')
      view.unmount()
      wrapper = undefined
      expect(clearTimeoutSpy).toHaveBeenCalled()
      await vi.advanceTimersByTimeAsync(500)
    } finally {
      wrapper?.unmount()
      wrapper = undefined
      vi.useRealTimers()
    }
  })
})
