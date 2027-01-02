// Copyright (c) 2026 ais2api contributors
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import DiagnosticsView from './DiagnosticsView.vue'
import type { DebugLoggingState } from '../api/types'
import { toasts } from '../stores/ui'

const backend = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn(), setDebugLogging: vi.fn(), download: vi.fn() }))
vi.mock('../api/client', () => ({
  api: { get: backend.get, post: backend.post },
  setDebugLogging: backend.setDebugLogging,
  describeError: (error: Error) => error.message,
}))
vi.mock('../stores/ui', async (original) => ({ ...(await original<typeof import('../stores/ui')>()), downloadFile: backend.download }))

const count = (total: number, last_7_days: number, today: number) => ({ total, last_7_days, today, last_at: 1792646460 })
const diagnostics = {
  version: '0.1.0',
  status: { running: true },
  logs: { sources: [] },
  events: {
    since: 1792000000,
    backends: {
      camoufox: { permission_denied: count(5, 3, 1), session_rebuild: count(2, 2, 0), backend_switch: count(1, 1, 1), novel_event: count(1, 1, 1) },
      spidermonkey: { login_redirect: count(4, 0, 0) },
    },
  },
}
let wrapper: VueWrapper | undefined
async function show() {
  wrapper = mount(DiagnosticsView, { global: { stubs: { RouterLink: true } } })
  await flushPromises()
  return wrapper
}

beforeEach(() => {
  backend.get.mockReset().mockImplementation((path: string) => Promise.resolve(path === '/diagnostics' ? diagnostics : {}))
  backend.post.mockReset()
  backend.setDebugLogging.mockReset()
  backend.download.mockReset()
  toasts.splice(0)
})
afterEach(() => { wrapper?.unmount(); wrapper = undefined })

it('lists every recorded event per backend with its recent counts', async () => {
  const view = await show()
  const table = view.findAll('table').find(t => t.text().includes('Camoufox'))!
  expect(table.findAll('th').map(th => th.text())).toEqual(['事件', 'Camoufox', 'SpiderMonkey'])
  const rows = table.findAll('tbody tr').map(row => row.findAll('td').map(td => td.text()))
  expect(rows.map(row => row[0])).toEqual(['403（Code 7）', '跳转登录页', '就地重建会话', '自动切换后端', 'novel_event'])
  expect(rows[0][1]).toContain('5')
  expect(rows[0][1]).toContain('近 7 天 3 · 今天 1')
  expect(rows[0][2]).toBe('0')
  expect(rows[1][2]).toContain('近 7 天 0 · 今天 0')
})

it('says when nothing has been counted yet', async () => {
  backend.get.mockImplementation((path: string) => Promise.resolve(path === '/diagnostics' ? { ...diagnostics, events: { since: 1, backends: {} } } : {}))
  const view = await show()
  expect(view.text()).toContain('还没有记录到任何事件')
})

it('downloads the safe report and says what it leaves out', async () => {
  backend.post.mockResolvedValue({ report: 'ais2api-diagnostics', format: 1 })
  const view = await show()
  await view.findAll('button').find(b => b.text().includes('导出报告'))!.trigger('click')
  await flushPromises()
  expect(backend.post).toHaveBeenCalledWith('/diagnostics/export')
  expect(backend.download.mock.calls[0][1]).toContain('"ais2api-diagnostics"')
  expect(toasts.at(-1)?.message).toContain('不含 Cookie、邮箱、账号 ID')
})

it('shows bundled runtime sources for SpiderMonkey, Camoufox and fpgen', async () => {
  backend.get.mockImplementation((path: string) =>
    Promise.resolve(
      path === '/diagnostics'
        ? {
            ...diagnostics,
            runtime: {
              build_mode: 'release',
              browser_configured: true,
              browser_exists: true,
              backends_needed: ['camoufox', 'spidermonkey'],
              fpgen_model: { tag: 'model-2/2026', source: 'embedded', state: 'installed' },
              camoufox: { source: 'bundle', pinned: '158.0.1-beta.41', state: 'installed', setup_needed: false },
              spidermonkey: { available: true, state: 'ready', setup_needed: false },
            },
          }
        : {},
    ),
  )
  const view = await show()
  const text = view.text()
  expect(text).toContain('内置就绪')
  expect(text).toContain('随包内置 · 158.0.1-beta.41')
  expect(text).toContain('内嵌 · model-2/2026')
})

it('renders privacy-safe proxy_pool summary metrics when present and omits section when absent', async () => {
  const withoutPool = await show()
  expect(withoutPool.text()).not.toContain('故障切换策略')
  withoutPool.unmount()
  wrapper = undefined

  backend.get.mockImplementation((path: string) =>
    Promise.resolve(
      path === '/diagnostics'
        ? {
            ...diagnostics,
            proxy_pool: {
              enabled: true,
              failover_policy: 'sticky_failover',
              count: 5,
              enabled_count: 4,
              healthy_count: 3,
              unhealthy_count: 1,
            },
          }
        : {},
    ),
  )
  const withPool = await show()
  const text = withPool.text()
  expect(text).toContain('代理池')
  expect(text).toContain('已启用')
  expect(text).toContain('粘性故障切换')
  expect(text).toContain('4 / 5')
  expect(text).toContain('健康节点')
  expect(text).toContain('不可用节点')
  expect(text).toContain('不包含任何代理地址、主机名或凭据')
  // Any unhealthy node marks the proxy pool status dot critical.
  const proxySection = withPool.findAll('section.settings-group').find((s) => s.text().includes('故障切换策略'))!
  expect(proxySection.find('.info-grid > div:first-child .dot.critical').exists()).toBe(true)

  // Raw JSON snapshot displays a sharing hint pointing users to diagnostic export.
  await withPool.get('button.expander').trigger('click')
  await flushPromises()
  expect(withPool.text()).toContain('对外分享时请优先使用上方「导出报告」')
  withPool.unmount()
  wrapper = undefined

  // Enabled with unknown/degraded nodes (healthy < enabled, 0 unhealthy) uses caution dot, not success.
  backend.get.mockImplementation((path: string) =>
    Promise.resolve(
      path === '/diagnostics'
        ? {
            ...diagnostics,
            proxy_pool: {
              enabled: true,
              failover_policy: 'strict',
              count: 2,
              enabled_count: 2,
              healthy_count: 1,
              unhealthy_count: 0,
            },
          }
        : {},
    ),
  )
  const partialView = await show()
  const partialSection = partialView.findAll('section.settings-group').find((s) => s.text().includes('故障切换策略'))!
  expect(partialSection.find('.info-grid > div:first-child .dot.caution').exists()).toBe(true)
  partialView.unmount()
  wrapper = undefined

  // Green dot only when enabled, enabled_count > 0, and every enabled node is healthy.
  backend.get.mockImplementation((path: string) =>
    Promise.resolve(
      path === '/diagnostics'
        ? {
            ...diagnostics,
            proxy_pool: {
              enabled: true,
              failover_policy: 'strict',
              count: 2,
              enabled_count: 2,
              healthy_count: 2,
              unhealthy_count: 0,
            },
          }
        : {},
    ),
  )
  const healthyView = await show()
  const healthySection = healthyView.findAll('section.settings-group').find((s) => s.text().includes('故障切换策略'))!
  expect(healthySection.find('.info-grid > div:first-child .dot.success').exists()).toBe(true)
})

it('renders timed debug logging controls, handles 5/10/30m presets, immediate stop, and API errors', async () => {
  const inactiveState: DebugLoggingState = {
    active: false,
    started_at_ms: 0,
    expires_at_ms: 0,
    duration_seconds: 0,
    remaining_seconds: 0,
    effective_level: 'info',
    configured_level: 'info',
    effective_http_audit: 'errors',
    configured_http_audit: 'errors',
  }
  const makeActive = (minutes: number): DebugLoggingState => ({
    active: true,
    started_at_ms: 1765000000000,
    expires_at_ms: 1765000000000 + minutes * 60 * 1000,
    duration_seconds: minutes * 60,
    remaining_seconds: minutes * 60,
    effective_level: 'debug',
    configured_level: 'info',
    effective_http_audit: 'all',
    configured_http_audit: 'errors',
  })

  backend.get.mockImplementation((path: string) =>
    Promise.resolve(path === '/diagnostics' ? { ...diagnostics, debug_logging: inactiveState } : {}),
  )
  const view = await show()
  const bar = () => view.get('.debug-logging-bar')
  expect(bar().text()).toContain('限时调试日志')
  expect(bar().text()).toContain('不写入 config.json')
  expect(bar().text()).toContain('未开启')

  for (const minutes of [5, 10, 30] as const) {
    backend.setDebugLogging.mockResolvedValueOnce(makeActive(minutes))
    await bar().findAll('button').find((b) => b.text().trim() === `${minutes} 分钟`)!.trigger('click')
    await flushPromises()
    expect(backend.setDebugLogging).toHaveBeenLastCalledWith({ enabled: true, duration_minutes: minutes })
    expect(bar().find('.countdown-badge').text()).toContain(`${String(minutes).padStart(2, '0')}:00`)
    expect(bar().text()).toContain('debug')
    expect(bar().text()).toContain('all')
  }

  backend.setDebugLogging.mockResolvedValueOnce(inactiveState)
  await bar().findAll('button').find((b) => b.text().includes('立即关闭'))!.trigger('click')
  await flushPromises()
  expect(backend.setDebugLogging).toHaveBeenLastCalledWith({ enabled: false })
  expect(bar().text()).toContain('未开启')

  backend.setDebugLogging.mockRejectedValueOnce(new Error('debug toggle failed'))
  await bar().findAll('button').find((b) => b.text().trim() === '10 分钟')!.trigger('click')
  await flushPromises()
  expect(bar().text()).toContain('debug toggle failed')
})

it('counts down active debug logging locally, refreshes diagnostics once at 00:00, and cleans up timer on unmount', async () => {
  vi.useFakeTimers()
  let diagCalls = 0
  const inactiveState: DebugLoggingState = {
    active: false,
    started_at_ms: 0,
    expires_at_ms: 0,
    duration_seconds: 0,
    remaining_seconds: 0,
    effective_level: 'info',
    configured_level: 'info',
    effective_http_audit: 'errors',
    configured_http_audit: 'errors',
  }
  const activeState: DebugLoggingState = {
    active: true,
    started_at_ms: 1765000000000,
    expires_at_ms: 1765000002000,
    duration_seconds: 300,
    remaining_seconds: 2,
    effective_level: 'debug',
    configured_level: 'info',
    effective_http_audit: 'all',
    configured_http_audit: 'errors',
  }
  backend.get.mockReset().mockImplementation((path: string) => {
    if (path !== '/diagnostics') return Promise.resolve({})
    diagCalls++
    return Promise.resolve({ ...diagnostics, debug_logging: diagCalls === 1 ? activeState : inactiveState })
  })

  try {
    const view = await show()
    const bar = () => view.get('.debug-logging-bar')
    expect(bar().find('.countdown-badge').text()).toContain('00:02')

    await vi.advanceTimersByTimeAsync(1000)
    expect(bar().find('.countdown-badge').text()).toContain('00:01')

    await vi.advanceTimersByTimeAsync(1000)
    await flushPromises()
    expect(diagCalls).toBe(2)
    expect(bar().text()).toContain('未开启')

    // No further polling ticks after expiry
    await vi.advanceTimersByTimeAsync(4000)
    expect(diagCalls).toBe(2)

    // Re-enabling starts timer and unmount cleans it up
    backend.setDebugLogging.mockResolvedValueOnce({ ...activeState, remaining_seconds: 600, duration_seconds: 600 })
    await bar().findAll('button').find((b) => b.text().trim() === '10 分钟')!.trigger('click')
    await flushPromises()
    expect(bar().find('.countdown-badge').text()).toContain('10:00')
    expect(vi.getTimerCount()).toBeGreaterThan(0)

    view.unmount()
    wrapper = undefined
    expect(vi.getTimerCount()).toBe(0)
    await vi.advanceTimersByTimeAsync(10000)
    expect(diagCalls).toBe(2)
  } finally {
    wrapper?.unmount()
    wrapper = undefined
    vi.useRealTimers()
  }
})

it('preserves POST debug logging update when an in-flight /diagnostics load resolves with stale state', async () => {
  const inactiveState: DebugLoggingState = {
    active: false,
    started_at_ms: 0,
    expires_at_ms: 0,
    duration_seconds: 0,
    remaining_seconds: 0,
    effective_level: 'info',
    configured_level: 'info',
    effective_http_audit: 'errors',
    configured_http_audit: 'errors',
  }
  const activeState: DebugLoggingState = {
    active: true,
    started_at_ms: 1765000000000,
    expires_at_ms: 1765000600000,
    duration_seconds: 600,
    remaining_seconds: 600,
    effective_level: 'debug',
    configured_level: 'info',
    effective_http_audit: 'all',
    configured_http_audit: 'errors',
  }

  let diagCalls = 0
  let resolveSecondLoad!: (value: unknown) => void
  backend.get.mockReset().mockImplementation((path: string) => {
    if (path !== '/diagnostics') return Promise.resolve({})
    diagCalls++
    if (diagCalls === 1) {
      return Promise.resolve({
        ...diagnostics,
        status: { ...diagnostics.status, debug_logging_active: false, debug_logging_remaining_seconds: 0 },
        debug_logging: inactiveState,
      })
    }
    return new Promise((resolve) => {
      resolveSecondLoad = resolve
    })
  })

  const view = await show()
  const bar = () => view.get('.debug-logging-bar')
  expect(bar().text()).toContain('未开启')

  // Trigger manual refresh (GET /diagnostics in flight)
  const refreshPageBtn = view.findAll('button').find((b) => b.text().trim() === '刷新')!
  await refreshPageBtn.trigger('click')

  // User enables debug logging while GET is still in flight
  backend.setDebugLogging.mockResolvedValueOnce(activeState)
  await bar().findAll('button').find((b) => b.text().trim() === '10 分钟')!.trigger('click')
  await flushPromises()
  expect(bar().find('.countdown-badge').text()).toContain('10:00')

  // Stale GET resolves later with inactive state -> must NOT overwrite active debug_logging or status fields
  resolveSecondLoad({
    ...diagnostics,
    status: { ...diagnostics.status, debug_logging_active: false, debug_logging_remaining_seconds: 0 },
    debug_logging: inactiveState,
  })
  await flushPromises()
  expect(bar().find('.countdown-badge').text()).toContain('10:00')
  expect(bar().text()).toContain('立即关闭')
  // Raw JSON preview also reflects merged status fields rather than stale false/0
  const rawToggle = view.findAll('button').find((b) => b.text().includes('查看 JSON'))
  expect(rawToggle).toBeDefined()
  await rawToggle!.trigger('click')
  await flushPromises()
  expect(view.text()).toContain('"debug_logging_active": true')
  expect(view.text()).toContain('"debug_logging_remaining_seconds": 600')
})

it('keeps page refresh button enabled when expiry sync completes during an in-flight load', async () => {
  vi.useFakeTimers()
  const inactiveState: DebugLoggingState = {
    active: false,
    started_at_ms: 0,
    expires_at_ms: 0,
    duration_seconds: 0,
    remaining_seconds: 0,
    effective_level: 'info',
    configured_level: 'info',
    effective_http_audit: 'errors',
    configured_http_audit: 'errors',
  }
  const expiringState: DebugLoggingState = {
    active: true,
    started_at_ms: 1765000000000,
    expires_at_ms: 1765000002000,
    duration_seconds: 300,
    remaining_seconds: 2,
    effective_level: 'debug',
    configured_level: 'info',
    effective_http_audit: 'all',
    configured_http_audit: 'errors',
  }

  let diagCalls = 0
  let resolveSlowLoad!: (value: unknown) => void
  backend.get.mockReset().mockImplementation((path: string) => {
    if (path !== '/diagnostics') return Promise.resolve({})
    diagCalls++
    if (diagCalls === 1) {
      return Promise.resolve({
        ...diagnostics,
        status: { ...diagnostics.status, debug_logging_active: true, debug_logging_remaining_seconds: 2 },
        debug_logging: expiringState,
      })
    }
    if (diagCalls === 2) {
      // Slow manual page refresh still holding stale active state
      return new Promise((resolve) => {
        resolveSlowLoad = resolve
      })
    }
    // Expiry sync returns quickly with inactive state
    return Promise.resolve({
      ...diagnostics,
      status: { ...diagnostics.status, debug_logging_active: false, debug_logging_remaining_seconds: 0 },
      debug_logging: inactiveState,
    })
  })

  try {
    const view = await show()
    const refreshBtn = () => view.findAll('button').find((b) => b.text().trim() === '刷新')!
    const bar = () => view.get('.debug-logging-bar')
    expect(bar().find('.countdown-badge').text()).toContain('00:02')

    // Start manual page refresh (in flight)
    await refreshBtn().trigger('click')
    expect(refreshBtn().attributes('disabled')).toBeDefined()

    // While load() is still pending, countdown hits 0 and expiry sync completes
    await vi.advanceTimersByTimeAsync(2000)
    await flushPromises()
    expect(diagCalls).toBe(3)
    expect(bar().text()).toContain('未开启')

    // Now the earlier slow load() resolves with stale active state -> refresh button MUST re-enable and inactive state MUST stick
    resolveSlowLoad({
      ...diagnostics,
      status: { ...diagnostics.status, debug_logging_active: true, debug_logging_remaining_seconds: 2 },
      debug_logging: expiringState,
    })
    await flushPromises()
    expect(refreshBtn().attributes('disabled')).toBeUndefined()
    expect(bar().text()).toContain('未开启')
    expect(vi.getTimerCount()).toBe(0)
  } finally {
    wrapper?.unmount()
    wrapper = undefined
    vi.useRealTimers()
  }
})

it('continues bounded expiry retries and surfaces uncertain state when manual refresh fails during expiry sync', async () => {
  vi.useFakeTimers()
  const expiringState: DebugLoggingState = {
    active: true,
    started_at_ms: 1765000000000,
    expires_at_ms: 1765000001000,
    duration_seconds: 300,
    remaining_seconds: 1,
    effective_level: 'debug',
    configured_level: 'info',
    effective_http_audit: 'all',
    configured_http_audit: 'errors',
  }

  let diagCalls = 0
  let rejectExpirySync!: (err: Error) => void
  let rejectManualLoad!: (err: Error) => void
  backend.get.mockReset().mockImplementation((path: string) => {
    if (path !== '/diagnostics') return Promise.resolve({})
    diagCalls++
    if (diagCalls === 1) {
      return Promise.resolve({ ...diagnostics, debug_logging: expiringState })
    }
    if (diagCalls === 2) {
      // First expiry sync in flight
      return new Promise((_, reject) => {
        rejectExpirySync = reject
      })
    }
    if (diagCalls === 3) {
      // Manual page refresh triggered while expiry sync is pending
      return new Promise((_, reject) => {
        rejectManualLoad = reject
      })
    }
    // Subsequent retries also fail
    return Promise.reject(new Error('still offline'))
  })

  try {
    const view = await show()
    const refreshBtn = () => view.findAll('button').find((b) => b.text().trim() === '刷新')!
    const bar = () => view.get('.debug-logging-bar')

    // Trigger expiry sync (call 2)
    await vi.advanceTimersByTimeAsync(1000)
    await flushPromises()
    expect(diagCalls).toBe(2)

    // User clicks manual page refresh while expiry sync is in flight (call 3)
    await refreshBtn().trigger('click')
    expect(diagCalls).toBe(3)

    // Both manual load and expiry sync fail -> loadError shown, refresh button re-enabled, and expiry sync retries 3 times
    rejectManualLoad(new Error('page refresh failed'))
    rejectExpirySync(new Error('expiry sync failed'))
    await flushPromises()
    expect(refreshBtn().attributes('disabled')).toBeUndefined()
    expect(view.text()).toContain('page refresh failed')

    await vi.advanceTimersByTimeAsync(2000)
    await flushPromises()
    await vi.advanceTimersByTimeAsync(2000)
    await flushPromises()
    await vi.advanceTimersByTimeAsync(2000)
    await flushPromises()
    expect(diagCalls).toBe(6)
    expect(bar().text()).toContain('状态待确认')
    expect(bar().findAll('button').some((b) => b.text().includes('刷新状态'))).toBe(true)

    // Clicking manual "刷新状态" keeps button mounted while refreshing
    let resolveManualStatus!: (value: unknown) => void
    backend.get.mockImplementation((path: string) => {
      if (path !== '/diagnostics') return Promise.resolve({})
      return new Promise((resolve) => {
        resolveManualStatus = resolve
      })
    })
    const statusRefreshBtn = () => bar().findAll('button').find((b) => b.text().includes('刷新状态'))
    await statusRefreshBtn()!.trigger('click')
    expect(statusRefreshBtn()).toBeDefined()
    expect(statusRefreshBtn()!.attributes('disabled')).toBeDefined()

    resolveManualStatus({
      ...diagnostics,
      debug_logging: {
        active: false,
        started_at_ms: 0,
        expires_at_ms: 0,
        duration_seconds: 0,
        remaining_seconds: 0,
        effective_level: 'info',
        configured_level: 'info',
        effective_http_audit: 'errors',
        configured_http_audit: 'errors',
      },
    })
    await flushPromises()
    expect(bar().text()).toContain('未开启')
  } finally {
    wrapper?.unmount()
    wrapper = undefined
    vi.useRealTimers()
  }
})

it('ignores stale expiry sync when manual page load succeeds with a newer active debug_logging state', async () => {
  vi.useFakeTimers()
  const expiringState: DebugLoggingState = {
    active: true,
    started_at_ms: 1765000000000,
    expires_at_ms: 1765000001000,
    duration_seconds: 300,
    remaining_seconds: 1,
    effective_level: 'debug',
    configured_level: 'info',
    effective_http_audit: 'all',
    configured_http_audit: 'errors',
  }
  const renewedState: DebugLoggingState = {
    active: true,
    started_at_ms: 1765000010000,
    expires_at_ms: 1765000610000,
    duration_seconds: 600,
    remaining_seconds: 600,
    effective_level: 'debug',
    configured_level: 'info',
    effective_http_audit: 'all',
    configured_http_audit: 'errors',
  }
  const staleInactiveState: DebugLoggingState = {
    active: false,
    started_at_ms: 0,
    expires_at_ms: 0,
    duration_seconds: 0,
    remaining_seconds: 0,
    effective_level: 'info',
    configured_level: 'info',
    effective_http_audit: 'errors',
    configured_http_audit: 'errors',
  }

  let diagCalls = 0
  let resolveStaleExpiry!: (value: unknown) => void
  backend.get.mockReset().mockImplementation((path: string) => {
    if (path !== '/diagnostics') return Promise.resolve({})
    diagCalls++
    if (diagCalls === 1) return Promise.resolve({ ...diagnostics, debug_logging: expiringState })
    if (diagCalls === 2) {
      return new Promise((resolve) => {
        resolveStaleExpiry = resolve
      })
    }
    return Promise.resolve({
      ...diagnostics,
      status: { ...diagnostics.status, debug_logging_active: true, debug_logging_remaining_seconds: 600 },
      debug_logging: renewedState,
    })
  })

  try {
    const view = await show()
    const bar = () => view.get('.debug-logging-bar')
    const refreshBtn = () => view.findAll('button').find((b) => b.text().trim() === '刷新')!

    // Expiry sync starts (call 2, suspended)
    await vi.advanceTimersByTimeAsync(1000)
    await flushPromises()
    expect(diagCalls).toBe(2)

    // Manual page refresh completes with renewed active 10m state (call 3)
    await refreshBtn().trigger('click')
    await flushPromises()
    expect(diagCalls).toBe(3)
    expect(bar().find('.countdown-badge').text()).toContain('10:00')

    // Earlier expiry sync resolves later with stale inactive -> must NOT overwrite the newer renewed state
    resolveStaleExpiry({ ...diagnostics, debug_logging: staleInactiveState })
    await flushPromises()
    expect(bar().find('.countdown-badge').text()).toContain('10:00')
    expect(bar().text()).toContain('立即关闭')
  } finally {
    wrapper?.unmount()
    wrapper = undefined
    vi.useRealTimers()
  }
})
