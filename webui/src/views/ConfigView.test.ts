// Copyright (c) 2026 ais2api contributors
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import ConfigView from './ConfigView.vue'
import type { Config } from '../api/types'
import { confirmState, settleConfirm } from '../stores/ui'

const backend = vi.hoisted(() => ({ get: vi.fn(), patch: vi.fn(), post: vi.fn() }))
vi.mock('../api/client', () => ({
  ApiError: class extends Error {},
  api: backend,
  describeError: (error: Error) => error.message,
}))

let config: Config
let wrapper: VueWrapper | undefined
async function show() {
  wrapper = mount(ConfigView)
  await flushPromises()
  return wrapper
}
const retrySwitch = () => wrapper!.get<HTMLInputElement>('input[aria-label="续接失败自动重试"]')
const retryCount = () => wrapper!.get<HTMLInputElement>('input[id="f-limits.max_continuation_retries"]')
const saveButton = () => wrapper!.get<HTMLButtonElement>('.save-bar button.accent')

beforeEach(() => {
  config = {
    bind: '127.0.0.1', port: 18451, proxy: '', browser_proxy_relay: false,
    data_dir: 'data', browser_executable: '', headless: true,
    ignore_unsupported_parameters: false, search_model_drop_functions: true,
    continuation_retry_enabled: true, browser_idle_seconds: 0, nonstream_keepalive_seconds: 0,
    cookie_import_max_accounts: 8, cookie_import_timeout_seconds: 180,
    limits: { request_bytes: 33554432, object_bytes: 67108864, relay_bytes: 1048576,
      queue_size: 8, queue_seconds: 30, response_header_seconds: 120, generation_seconds: 240, stream_idle_seconds: 240,
      max_attempts: 3, max_continuation_retries: 1 },
  }
  backend.get.mockReset().mockImplementation(async () => ({ config, restart_required: false, config_file: 'config.json' }))
  backend.patch.mockReset().mockImplementation(async (_path: string, patch: Config) => {
    config = { ...config, ...patch, limits: { ...config.limits, ...patch.limits } }
    return { saved: true, applied: true, restart_required: false }
  })
  backend.post.mockReset().mockResolvedValue({ valid: true, restart_required: false })
})
afterEach(() => { wrapper?.unmount(); wrapper = undefined })

it('shows the default enabled policy without creating unsaved changes', async () => {
  const view = await show()
  expect(retrySwitch().element.checked).toBe(true)
  expect(retryCount().element.value).toBe('1')
  expect(retryCount().element.disabled).toBe(false)
  expect(view.text()).toContain('整条回答共享额外补试次数')
  expect(view.find('.save-bar').exists()).toBe(false)
})

it('saves a disabled policy while preserving the count across re-enabling', async () => {
  await show()
  await retryCount().setValue('3')
  await retrySwitch().setValue(false)
  expect(retryCount().element.disabled).toBe(true)
  expect(retryCount().element.value).toBe('3')
  await saveButton().trigger('click')
  await flushPromises()
  expect(backend.patch).toHaveBeenLastCalledWith('/config', {
    continuation_retry_enabled: false, limits: { max_continuation_retries: 3 },
  })
  await retrySwitch().setValue(true)
  expect(retryCount().element.disabled).toBe(false)
  expect(retryCount().element.value).toBe('3')
  await saveButton().trigger('click')
  await flushPromises()
  expect(backend.patch).toHaveBeenLastCalledWith('/config', { continuation_retry_enabled: true })
})

it.each(['0', '17', '1.5', ''])('rejects an invalid retry count %j before saving', async (value) => {
  await show()
  await retryCount().setValue(value)
  expect(retryCount().attributes('aria-invalid')).toBe('true')
  expect(saveButton().element.disabled).toBe(true)
  expect(backend.patch).not.toHaveBeenCalled()
})

it('loads a saved disabled policy and validates the upper bound without restarting', async () => {
  config.continuation_retry_enabled = false
  config.limits!.max_continuation_retries = 5
  await show()
  expect(retryCount().element.disabled).toBe(true)
  expect(retryCount().element.value).toBe('5')
  await retrySwitch().setValue(true)
  await retryCount().setValue('16')
  const validate = wrapper!.findAll('button').find((button) => button.text() === '校验')!
  await validate.trigger('click')
  await flushPromises()
  expect(backend.post).toHaveBeenCalledWith('/config/validate', {
    continuation_retry_enabled: true, limits: { max_continuation_retries: 16 },
  })
  expect(wrapper!.text()).toContain('校验通过，保存后立即生效')
})

it('saves the non-streaming keepalive interval and rejects values above 120 seconds', async () => {
  await show()
  const keepalive = () => wrapper!.get<HTMLInputElement>('input[id="f-nonstream_keepalive_seconds"]')
  expect(keepalive().element.value).toBe('0')
  await keepalive().setValue('121')
  expect(keepalive().attributes('aria-invalid')).toBe('true')
  expect(saveButton().element.disabled).toBe(true)
  await keepalive().setValue('10')
  await saveButton().trigger('click')
  await flushPromises()
  expect(backend.patch).toHaveBeenLastCalledWith('/config', { nonstream_keepalive_seconds: 10 })
})

it('validates admin_key minimum length and request_bytes upper bound', async () => {
  await show()
  const adminKey = () => wrapper!.get<HTMLInputElement>('input[id="f-admin-key"]')
  for (const invalid of ['short', '1234567', 'admin', 'has space']) {
    await adminKey().setValue(invalid)
    expect(adminKey().attributes('aria-invalid')).toBe('true')
    expect(saveButton().element.disabled).toBe(true)
  }
  await adminKey().setValue('strong-admin-8')
  expect(adminKey().attributes('aria-invalid')).toBeUndefined()
  expect(saveButton().element.disabled).toBe(false)

  await adminKey().setValue('')
  const requestBytes = () => wrapper!.get<HTMLInputElement>('input[id="f-limits.request_bytes"]')
  await requestBytes().setValue(String(64 * 1024 * 1024 + 1))
  expect(requestBytes().attributes('aria-invalid')).toBe('true')
  expect(saveButton().element.disabled).toBe(true)
  await requestBytes().setValue(String(64 * 1024 * 1024))
  expect(requestBytes().attributes('aria-invalid')).toBeUndefined()
  expect(saveButton().element.disabled).toBe(false)
})

it('validates and saves limits.response_header_seconds without requiring a restart', async () => {
  await show()
  const headerTimeout = () => wrapper!.get<HTMLInputElement>('input[id="f-limits.response_header_seconds"]')
  expect(headerTimeout().element.value).toBe('120')
  for (const invalid of ['0', '1.5', '', '4294967296']) {
    await headerTimeout().setValue(invalid)
    expect(headerTimeout().attributes('aria-invalid')).toBe('true')
    expect(saveButton().element.disabled).toBe(true)
  }
  await headerTimeout().setValue('180')
  expect(headerTimeout().attributes('aria-invalid')).toBeUndefined()
  const validate = wrapper!.findAll('button').find((button) => button.text() === '校验')!
  await validate.trigger('click')
  await flushPromises()
  expect(backend.post).toHaveBeenCalledWith('/config/validate', {
    limits: { response_header_seconds: 180 },
  })
  expect(wrapper!.text()).toContain('校验通过，保存后立即生效')
  await saveButton().trigger('click')
  await flushPromises()
  expect(backend.patch).toHaveBeenLastCalledWith('/config', {
    limits: { response_header_seconds: 180 },
  })
})

it('confirms before disabling admin_http_enabled and sends confirm_remote_lockout', async () => {
  const view = await show()
  const toggle = () => view.get<HTMLInputElement>('input[aria-label="启用 HTTP 管理与 WebUI"]')
  expect(toggle().element.checked).toBe(true)
  expect(view.find('.save-bar').exists()).toBe(false)

  await toggle().setValue(false)
  expect(view.find('.save-bar').exists()).toBe(true)

  // Cancelling the confirmation aborts the PATCH request.
  await saveButton().trigger('click')
  expect(confirmState.open).toBe(true)
  settleConfirm(false)
  await flushPromises()
  expect(backend.patch).not.toHaveBeenCalled()

  // Confirming sends confirm_remote_lockout: true along with admin_http_enabled: false.
  await saveButton().trigger('click')
  expect(confirmState.open).toBe(true)
  settleConfirm(true)
  await flushPromises()
  expect(backend.patch).toHaveBeenLastCalledWith('/config', {
    admin_http_enabled: false,
    confirm_remote_lockout: true,
  })
})
