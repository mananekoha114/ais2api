// Copyright (c) 2026 ais2api contributors
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import DiagnosticsView from './DiagnosticsView.vue'
import { toasts } from '../stores/ui'

const backend = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn(), download: vi.fn() }))
vi.mock('../api/client', () => ({
  api: { get: backend.get, post: backend.post },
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
