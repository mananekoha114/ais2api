// Copyright (c) 2026 ais2api contributors
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import DashboardView from './DashboardView.vue'

const backend = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn() }))

vi.mock('../api/client', () => ({
  api: backend,
  describeError: (error: Error) => error.message,
  runOperation: vi.fn(),
}))

vi.mock('../stores/service', () => ({
  service: { status: null, reachable: true, lastError: '', updatedAt: 0 },
  refreshStatus: vi.fn().mockResolvedValue(undefined),
}))

vi.mock('../stores/ui', () => ({
  notify: vi.fn(),
  notifyError: vi.fn(),
}))

let wrapper: VueWrapper | undefined

beforeEach(() => {
  backend.get.mockReset()
  backend.post.mockReset()
})

afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
})

it('passes AbortSignal to all dashboard api.get calls and aborts cleanly on unmount', async () => {
  const capturedSignals: AbortSignal[] = []
  backend.get.mockImplementation((_path: string, options?: { signal?: AbortSignal }) => {
    if (options?.signal) capturedSignals.push(options.signal)
    return new Promise((_resolve, reject) => {
      options?.signal?.addEventListener(
        'abort',
        () => reject(new DOMException('Aborted', 'AbortError')),
        { once: true },
      )
    })
  })

  wrapper = mount(DashboardView, {
    global: { stubs: { RouterLink: true } },
  })
  await flushPromises()

  expect(capturedSignals).toHaveLength(4)
  expect(capturedSignals.every((s) => !s.aborted)).toBe(true)

  wrapper.unmount()
  wrapper = undefined
  await flushPromises()

  expect(capturedSignals.every((s) => s.aborted)).toBe(true)
})
