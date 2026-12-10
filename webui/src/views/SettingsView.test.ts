// Copyright (c) 2026 ais2api contributors
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
import { mount, type VueWrapper } from '@vue/test-utils'
import { createMemoryHistory, createRouter } from 'vue-router'
import { afterEach, expect, it, vi } from 'vitest'

vi.mock('/favicon.svg', () => ({ default: '/favicon.svg' }))

import SettingsView from './SettingsView.vue'

let wrapper: VueWrapper | undefined

afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
})

it('separates browser-local session settings from server admin_key configuration', async () => {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/settings', component: SettingsView },
      { path: '/config', component: { template: '<div />' } },
    ],
  })
  await router.push('/settings')
  await router.isReady()

  wrapper = mount(SettingsView, {
    global: { plugins: [router] },
  })

  expect(wrapper.text()).toContain('浏览器会话与连接')
  expect(wrapper.text()).toContain('网关配置（服务端）')
  expect(wrapper.text()).toContain('前往服务配置')
  const configLink = wrapper.find('a[href="/config"]')
  expect(configLink.exists()).toBe(true)
  expect(wrapper.find('a[href="/change-password"]').exists()).toBe(false)
})
