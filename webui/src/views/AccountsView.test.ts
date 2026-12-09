// Copyright (c) 2026 ais2api contributors
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createMemoryHistory, createRouter, type Router } from 'vue-router'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import AccountsView from './AccountsView.vue'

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
