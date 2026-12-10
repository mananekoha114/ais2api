// Copyright (c) 2026 ais2api contributors
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import ImportAccountDialog from './ImportAccountDialog.vue'

const backend = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn() }))
vi.mock('../api/client', () => ({
  api: backend,
  describeError: (error: Error) => error.message,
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

it('fetches cookie_import_max_accounts when opened and renders dynamic 0..N-1 range', async () => {
  backend.get.mockResolvedValue({
    config: { cookie_import_max_accounts: 12 },
    config_file: 'config.json',
    restart_required: false,
  })
  wrapper = mount(ImportAccountDialog, {
    props: { open: true },
    global: { stubs: { Teleport: true } },
  })
  await flushPromises()

  const verifyTab = wrapper.findAll('button[role="tab"]')[1]!
  await verifyTab.trigger('click')
  expect(backend.get).toHaveBeenCalledWith('/config', expect.objectContaining({ signal: expect.any(AbortSignal) }))
  expect(wrapper.text()).toContain('依次探测 0–11')
})

it('falls back to 0–7 when /config fails or omits cookie_import_max_accounts', async () => {
  backend.get.mockRejectedValue(new Error('network error'))
  wrapper = mount(ImportAccountDialog, {
    props: { open: true },
    global: { stubs: { Teleport: true } },
  })
  await flushPromises()

  const verifyTab = wrapper.findAll('button[role="tab"]')[1]!
  await verifyTab.trigger('click')
  expect(wrapper.text()).toContain('依次探测 0–7')
})

it('uses explicit maxAccounts prop without fetching /config', async () => {
  wrapper = mount(ImportAccountDialog, {
    props: { open: true, maxAccounts: 4 },
    global: { stubs: { Teleport: true } },
  })
  await flushPromises()

  const verifyTab = wrapper.findAll('button[role="tab"]')[1]!
  await verifyTab.trigger('click')
  expect(backend.get).not.toHaveBeenCalled()
  expect(wrapper.text()).toContain('依次探测 0–3')
})
