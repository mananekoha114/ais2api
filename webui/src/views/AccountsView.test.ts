// Copyright (c) 2026 ais2api contributors
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createMemoryHistory, createRouter, type Router } from 'vue-router'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import AccountsView from './AccountsView.vue'
import type { Account, ProxyPoolStatus } from '../api/types'

const backend = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn(), patch: vi.fn(), delete: vi.fn() }))

vi.mock('../api/client', () => ({
  api: backend,
  describeError: (error: Error) => error.message,
  enc: encodeURIComponent,
  runOperation: vi.fn(),
}))

vi.mock('../stores/service', () => ({
  service: { status: null },
  refreshStatus: vi.fn(),
}))

let wrapper: VueWrapper | undefined
let router: Router

beforeEach(() => {
  backend.get.mockReset().mockImplementation((path: string) => {
    if (path === '/accounts/active') {
      return Promise.resolve({
        accounts: [
          {
            id: 'acc_demo_1',
            name: 'Demo Account',
            email: 'demo@example.com',
            disabled: false,
            expired: false,
            failures: [],
          },
        ],
        preferred_account_id: 'acc_demo_1',
      })
    }
    if (path === '/quotas') {
      return Promise.resolve({ source: 'embedded', refreshing: false, models: {} })
    }
    return Promise.resolve({})
  })
})

afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
})

it('navigates to /logs?account_id=<id> when clicking 查看日志 on an account', async () => {
  router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/accounts', component: AccountsView },
      { path: '/logs', component: { template: '<div />' } },
    ],
  })
  await router.push('/accounts')
  await router.isReady()
  wrapper = mount(AccountsView, { global: { plugins: [router], stubs: { Teleport: true } } })
  await flushPromises()

  const logBtn = wrapper.find('.view-logs')
  expect(logBtn.exists()).toBe(true)
  expect(logBtn.text()).toContain('查看日志')
  await logBtn.trigger('click')
  await flushPromises()

  expect(router.currentRoute.value.path).toBe('/logs')
  expect(router.currentRoute.value.query).toEqual({ account_id: 'acc_demo_1' })
})

it('passes an AbortSignal to api.get and aborts in-flight loads on unmount without setting loadError', async () => {
  let capturedSignal: AbortSignal | undefined
  backend.get.mockReset().mockImplementation((path: string, options?: { signal?: AbortSignal }) => {
    if (path === '/accounts/active') {
      capturedSignal = options?.signal
      return new Promise((_resolve, reject) => {
        options?.signal?.addEventListener(
          'abort',
          () => reject(new DOMException('Aborted', 'AbortError')),
          { once: true },
        )
      })
    }
    return Promise.resolve({})
  })

  router = createRouter({
    history: createMemoryHistory(),
    routes: [{ path: '/accounts', component: AccountsView }],
  })
  await router.push('/accounts')
  await router.isReady()
  wrapper = mount(AccountsView, { global: { plugins: [router], stubs: { Teleport: true } } })
  await flushPromises()

  expect(capturedSignal).toBeDefined()
  expect(capturedSignal?.aborted).toBe(false)

  wrapper.unmount()
  wrapper = undefined
  await flushPromises()

  expect(capturedSignal?.aborted).toBe(true)
})

async function mountAccounts(accounts: Account[], proxyPool?: ProxyPoolStatus) {
  backend.get.mockReset().mockImplementation((path: string) => {
    if (path === '/accounts/active') {
      return Promise.resolve({ accounts, preferred_account_id: accounts[0]?.id ?? null })
    }
    if (path === '/proxies') {
      return Promise.resolve(
        proxyPool ?? {
          enabled: false,
          failover_policy: 'strict',
          health_check_interval_seconds: 300,
          proxies: [],
        },
      )
    }
    if (path === '/quotas') {
      return Promise.resolve({
        refreshing: false,
        error: '',
        source: { url: '', fetched_at: 0, attempted_at: 0, error: '', published_at: '', models: 0, embedded: true },
        models: {},
      })
    }
    return Promise.resolve({})
  })
  backend.patch.mockReset().mockResolvedValue({})

  router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/accounts', component: AccountsView },
      { path: '/logs', component: { template: '<div />' } },
    ],
  })
  await router.push('/accounts')
  await router.isReady()
  wrapper = mount(AccountsView, { global: { plugins: [router], stubs: { Teleport: true } } })
  await flushPromises()
  return wrapper
}

const samplePool: ProxyPoolStatus = {
  enabled: true,
  failover_policy: 'sticky_failover',
  health_check_interval_seconds: 300,
  proxies: [
    {
      id: 'us-1',
      name: 'US West',
      url_redacted: 'http://***@proxy-us.example.com:8080',
      has_credentials: true,
      enabled: true,
      relay: null,
      status: 'healthy',
      consecutive_failures: 0,
      last_checked_at: 1_800_000_000,
      last_success_at: 1_800_000_000,
      last_latency_ms: 40,
      unhealthy_until: 0,
      last_error: '',
      bound_accounts: 2,
    },
    {
      id: 'jp-1',
      name: 'Tokyo',
      url_redacted: 'socks5://proxy-jp.example.com:1080',
      has_credentials: false,
      enabled: true,
      relay: true,
      status: 'healthy',
      consecutive_failures: 0,
      last_checked_at: 1_800_000_000,
      last_success_at: 1_800_000_000,
      last_latency_ms: 55,
      unhealthy_until: 0,
      last_error: '',
      bound_accounts: 1,
    },
    {
      id: 'eu-1',
      name: 'Frankfurt',
      url_redacted: 'http://proxy-eu.example.com:8080',
      has_credentials: false,
      enabled: false,
      relay: false,
      status: 'disabled',
      consecutive_failures: 0,
      last_checked_at: 0,
      last_success_at: 0,
      last_latency_ms: 0,
      unhealthy_until: 0,
      last_error: '',
      bound_accounts: 0,
    },
  ],
}

it('hides redundant proxy chip when proxy pool is disabled and account uses unpinned global proxy', async () => {
  const view = await mountAccounts(
    [
      {
        id: 'acc_global',
        name: 'Default Global',
        proxy_id: '',
        proxy_pinned: false,
        effective_proxy_id: 'global',
        proxy_status: 'global',
      },
    ],
    { ...samplePool, enabled: false },
  )
  expect(view.find('.proxy-meta').exists()).toBe(false)
})

it('renders proxy exit badge and status for healthy, unhealthy, failover, pinned, direct, and global accounts', async () => {
  const view = await mountAccounts(
    [
      {
        id: 'acc_healthy',
        name: 'Healthy Auto',
        proxy_id: 'us-1',
        proxy_pinned: false,
        effective_proxy_id: 'us-1',
        proxy_status: 'healthy',
      },
      {
        id: 'acc_unhealthy',
        name: 'Unhealthy Pinned',
        proxy_id: 'us-1',
        proxy_pinned: true,
        effective_proxy_id: 'us-1',
        proxy_status: 'unhealthy',
      },
      {
        id: 'acc_failover',
        name: 'Sticky Failover',
        proxy_id: 'us-1',
        proxy_pinned: true,
        effective_proxy_id: 'jp-1',
        proxy_status: 'healthy',
      },
      {
        id: 'acc_direct',
        name: 'Direct Exit',
        proxy_id: 'direct',
        proxy_pinned: true,
        effective_proxy_id: 'direct',
        proxy_status: 'direct',
      },
      {
        id: 'acc_global',
        name: 'Global Pinned',
        proxy_id: 'global',
        proxy_pinned: true,
        effective_proxy_id: 'global',
        proxy_status: 'global',
      },
    ],
    samplePool,
  )

  const cards = view.findAll('li.account')
  expect(cards).toHaveLength(5)

  const healthyMeta = cards[0].get('.proxy-meta')
  expect(healthyMeta.find('.dot.success').exists()).toBe(true)
  expect(healthyMeta.text()).toContain('US West (us-1)')
  expect(healthyMeta.text()).toContain('自动')

  const unhealthyMeta = cards[1].get('.proxy-meta')
  expect(unhealthyMeta.find('.dot.critical').exists()).toBe(true)
  expect(unhealthyMeta.text()).toContain('固定')
  expect(unhealthyMeta.text()).toContain('不可用')

  const failoverMeta = cards[2].get('.proxy-meta')
  expect(failoverMeta.find('.dot.success').exists()).toBe(true)
  expect(failoverMeta.text()).toContain('US West (us-1) → Tokyo (jp-1)')
  expect(failoverMeta.text()).toContain('故障切换')

  const directMeta = cards[3].get('.proxy-meta')
  expect(directMeta.text()).toContain('直连')
  expect(directMeta.text()).toContain('固定')

  const globalMeta = cards[4].get('.proxy-meta')
  expect(globalMeta.text()).toContain('全局代理')
  expect(globalMeta.text()).toContain('固定')
})

it('edits account proxy_id (pin to node, direct, global, unpin) and preserves missing node on rename-only save', async () => {
  const view = await mountAccounts(
    [
      {
        id: 'acc_auto',
        name: 'Auto Account',
        proxy_id: 'us-1',
        proxy_pinned: false,
        effective_proxy_id: 'us-1',
        proxy_status: 'healthy',
      },
      {
        id: 'acc_pinned',
        name: 'Pinned Account',
        proxy_id: 'jp-1',
        proxy_pinned: true,
        effective_proxy_id: 'jp-1',
        proxy_status: 'healthy',
      },
      {
        id: 'acc_missing',
        name: 'Legacy Node',
        proxy_id: 'removed-node',
        proxy_pinned: true,
        effective_proxy_id: 'removed-node',
        proxy_status: 'missing',
      },
    ],
    samplePool,
  )

  async function openEditDialog(cardIndex: number) {
    const card = view.findAll('li.account')[cardIndex]
    await card.get('button[aria-label="更多操作"]').trigger('click')
    await flushPromises()
    const editBtn = view.findAll('button.item').find((b) => b.text().includes('编辑账号'))!
    await editBtn.trigger('click')
    await flushPromises()
  }

  async function saveEditDialog() {
    const saveBtn = view.findAll('button.accent').find((b) => b.text() === '保存')!
    await saveBtn.trigger('click')
    await flushPromises()
  }

  // 1. Pin auto account to pool node us-1 (only sends proxy_id, not unchanged name).
  await openEditDialog(0)
  const proxySelect = () => view.get<HTMLSelectElement>('select#edit-account-proxy')
  expect(proxySelect().element.value).toBe('')
  await proxySelect().setValue('us-1')
  await saveEditDialog()
  expect(backend.patch).toHaveBeenLastCalledWith('/accounts/acc_auto', { proxy_id: 'us-1' })

  // 2. Pin to direct and global.
  await openEditDialog(0)
  await proxySelect().setValue('direct')
  await saveEditDialog()
  expect(backend.patch).toHaveBeenLastCalledWith('/accounts/acc_auto', { proxy_id: 'direct' })

  await openEditDialog(0)
  await proxySelect().setValue('global')
  await saveEditDialog()
  expect(backend.patch).toHaveBeenLastCalledWith('/accounts/acc_auto', { proxy_id: 'global' })

  // 3. Unpin pinned account back to automatic assignment ("").
  await openEditDialog(1)
  expect(proxySelect().element.value).toBe('jp-1')
  await proxySelect().setValue('')
  await saveEditDialog()
  expect(backend.patch).toHaveBeenLastCalledWith('/accounts/acc_pinned', { proxy_id: '' })

  // 4. Account pinned to a removed node keeps a fallback option; rename-only save does not clear proxy_id.
  await openEditDialog(2)
  expect(proxySelect().element.value).toBe('removed-node')
  expect(proxySelect().text()).toContain('removed-node（已从代理池移除）')
  const nameInput = view.get<HTMLInputElement>('input#edit-account-name')
  await nameInput.setValue('Legacy Node Renamed')
  await saveEditDialog()
  expect(backend.patch).toHaveBeenLastCalledWith('/accounts/acc_missing', { name: 'Legacy Node Renamed' })
  // Refresh reloads both accounts and /proxies after mutation.
  expect(backend.get.mock.calls.filter(([path]) => path === '/proxies').length).toBeGreaterThanOrEqual(6)
})

it('shows warning when /proxies fails, labels unknown node accurately, validates UTF-8 name bytes, and keeps dialog open on error', async () => {
  backend.get.mockReset().mockImplementation((path: string) => {
    if (path === '/accounts/active') {
      return Promise.resolve({
        accounts: [
          {
            id: 'acc_bound',
            name: 'Bound Account',
            proxy_id: 'us-1',
            proxy_pinned: true,
            effective_proxy_id: 'global',
            proxy_status: 'global',
          },
        ],
        preferred_account_id: 'acc_bound',
      })
    }
    if (path === '/proxies') {
      return Promise.reject(new Error('proxy endpoint unreachable'))
    }
    if (path === '/quotas') {
      return Promise.resolve({
        refreshing: false,
        error: '',
        source: { url: '', fetched_at: 0, attempted_at: 0, error: '', published_at: '', models: 0, embedded: true },
        models: {},
      })
    }
    return Promise.resolve({})
  })
  backend.patch.mockReset().mockRejectedValueOnce(new Error('invalid_proxy_id'))

  router = createRouter({
    history: createMemoryHistory(),
    routes: [{ path: '/accounts', component: AccountsView }],
  })
  await router.push('/accounts')
  await router.isReady()
  wrapper = mount(AccountsView, { global: { plugins: [router], stubs: { Teleport: true } } })
  await flushPromises()

  // Surfaces /proxies load error as a warning banner without hiding accounts.
  expect(wrapper.text()).toContain('无法加载代理池状态')
  expect(wrapper.text()).toContain('proxy endpoint unreachable')
  // Global fallback with stored pool binding is NOT mislabeled as failover.
  const proxyMeta = wrapper.get('.proxy-meta')
  expect(proxyMeta.text()).toContain('池未启用 · 已绑定 us-1')
  expect(proxyMeta.text()).not.toContain('故障切换')

  // Open edit dialog: fallback option says "节点状态未知" (not "已从代理池移除").
  await wrapper.get('button[aria-label="更多操作"]').trigger('click')
  await flushPromises()
  await wrapper.findAll('button.item').find((b) => b.text().includes('编辑账号'))!.trigger('click')
  await flushPromises()

  const proxySelect = wrapper.get<HTMLSelectElement>('select#edit-account-proxy')
  const nameInput = wrapper.get<HTMLInputElement>('input#edit-account-name')
  const saveBtn = () => wrapper!.findAll('button.accent').find((b) => b.text().includes('保存'))!
  expect(proxySelect.element.value).toBe('us-1')
  expect(proxySelect.text()).toContain('us-1（节点状态未知）')
  expect(proxySelect.text()).not.toContain('已从代理池移除')

  // Empty name or >200 UTF-8 bytes (e.g. 67 CJK chars = 201 bytes) disables save and shows error.
  await nameInput.setValue('   ')
  expect(nameInput.attributes('aria-invalid')).toBe('true')
  expect((saveBtn().element as HTMLButtonElement).disabled).toBe(true)

  await nameInput.setValue('测'.repeat(67))
  expect(nameInput.attributes('aria-invalid')).toBe('true')
  expect(wrapper.text()).toContain('201 字节')
  expect((saveBtn().element as HTMLButtonElement).disabled).toBe(true)

  // Restore valid name, switch proxy to direct, and verify failed PATCH keeps dialog open & preserves selection.
  await nameInput.setValue('Bound Account')
  expect(nameInput.attributes('aria-invalid')).toBeUndefined()
  await proxySelect.setValue('direct')
  expect((saveBtn().element as HTMLButtonElement).disabled).toBe(false)

  await saveBtn().trigger('click')
  await flushPromises()
  expect(backend.patch).toHaveBeenCalledWith('/accounts/acc_bound', { proxy_id: 'direct' })
  // Dialog stays open on failure and retains the selected proxy value.
  expect(wrapper.find('select#edit-account-proxy').exists()).toBe(true)
  expect(wrapper.get<HTMLSelectElement>('select#edit-account-proxy').element.value).toBe('direct')
  expect(wrapper.text()).toContain('invalid_proxy_id')
})
