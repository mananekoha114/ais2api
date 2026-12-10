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
  wrapper = mount(ConfigView, { global: { stubs: { RouterLink: true } } })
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
    config = {
      ...config,
      ...patch,
      limits: { ...config.limits, ...patch.limits },
      ...(patch.cooldown ? { cooldown: { ...config.cooldown, ...patch.cooldown } } : {}),
      ...(patch.downloads ? { downloads: { ...config.downloads, ...patch.downloads } } : {}),
      ...(patch.catalogs ? { catalogs: { ...config.catalogs, ...patch.catalogs } } : {}),
    }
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

it.each(['-1', '17', '1.5', ''])('rejects an invalid retry count %j before saving', async (value) => {
  await show()
  await retryCount().setValue(value)
  expect(retryCount().attributes('aria-invalid')).toBe('true')
  expect(saveButton().element.disabled).toBe(true)
  expect(backend.patch).not.toHaveBeenCalled()
})

it('accepts 0 for max_continuation_retries', async () => {
  await show()
  await retryCount().setValue('0')
  expect(retryCount().attributes('aria-invalid')).toBeUndefined()
  expect(saveButton().element.disabled).toBe(false)
  await saveButton().trigger('click')
  await flushPromises()
  expect(backend.patch).toHaveBeenLastCalledWith('/config', {
    limits: { max_continuation_retries: 0 },
  })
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

it('renders cooldown defaults cleanly when omitted by an older server', async () => {
  const view = await show()
  expect(view.text()).toContain('账号冷却')
  const cooldownToggle = view.get<HTMLInputElement>('input[aria-label="启用账号冷却"]')
  const dailyResetToggle = view.get<HTMLInputElement>('input[aria-label="日额度耗尽直冷至重置"]')
  const retryAfterToggle = view.get<HTMLInputElement>('input[aria-label="尊重上游 Retry-After"]')
  expect(cooldownToggle.element.checked).toBe(true)
  expect(dailyResetToggle.element.checked).toBe(true)
  expect(retryAfterToggle.element.checked).toBe(true)
  expect(view.get<HTMLInputElement>('input[id="f-cooldown.rate_limit_minute_seconds"]').element.value).toBe('60')
  expect(view.get<HTMLInputElement>('input[id="f-cooldown.rate_limit_model_seconds"]').element.value).toBe('20')
  expect(view.get<HTMLInputElement>('input[id="f-cooldown.rate_limit_day_seconds"]').element.value).toBe('60')
  expect(view.get<HTMLInputElement>('input[id="f-cooldown.permission_seconds"]').element.value).toBe('300')
  expect(view.get<HTMLInputElement>('input[id="f-cooldown.auth_seconds"]').element.value).toBe('300')
  expect(view.get<HTMLInputElement>('input[id="f-cooldown.probe_interval_seconds"]').element.value).toBe('20')
  expect(view.get<HTMLInputElement>('input[id="f-cooldown.congestion_window_seconds"]').element.value).toBe('30')
  expect(view.find('.save-bar').exists()).toBe(false)
})

it('disables cooldown sub-controls while preserving values and sends a partial patch', async () => {
  config.cooldown = {
    enabled: true,
    rate_limit_minute_seconds: 60,
    rate_limit_model_seconds: 25,
    rate_limit_day_seconds: 60,
    daily_reset_cooldown_enabled: true,
    permission_seconds: 300,
    auth_seconds: 300,
    respect_retry_after: false,
    probe_interval_seconds: 20,
    congestion_window_seconds: 30,
  }
  const view = await show()
  const cooldownToggle = () => view.get<HTMLInputElement>('input[aria-label="启用账号冷却"]')
  const dailyResetToggle = () => view.get<HTMLInputElement>('input[aria-label="日额度耗尽直冷至重置"]')
  const retryAfterToggle = () => view.get<HTMLInputElement>('input[aria-label="尊重上游 Retry-After"]')
  const modelSeconds = () => view.get<HTMLInputElement>('input[id="f-cooldown.rate_limit_model_seconds"]')
  const probeSeconds = () => view.get<HTMLInputElement>('input[id="f-cooldown.probe_interval_seconds"]')

  expect(retryAfterToggle().element.checked).toBe(false)
  expect(modelSeconds().element.value).toBe('25')
  expect(dailyResetToggle().element.disabled).toBe(false)
  expect(modelSeconds().element.disabled).toBe(false)

  await cooldownToggle().setValue(false)
  expect(dailyResetToggle().element.disabled).toBe(true)
  expect(retryAfterToggle().element.disabled).toBe(true)
  expect(modelSeconds().element.disabled).toBe(true)
  expect(probeSeconds().element.disabled).toBe(true)
  expect(modelSeconds().element.value).toBe('25')
  expect(retryAfterToggle().element.checked).toBe(false)
  expect(view.get('.save-bar').text()).toContain('1 项未保存的更改')

  await saveButton().trigger('click')
  await flushPromises()
  expect(backend.patch).toHaveBeenLastCalledWith('/config', {
    cooldown: { enabled: false },
  })

  await cooldownToggle().setValue(true)
  expect(dailyResetToggle().element.disabled).toBe(false)
  expect(modelSeconds().element.disabled).toBe(false)
  expect(modelSeconds().element.value).toBe('25')
  expect(retryAfterToggle().element.checked).toBe(false)
})

it('validates cooldown ranges, counts individual changes, and patches modified fields', async () => {
  const view = await show()
  const minuteSeconds = () => view.get<HTMLInputElement>('input[id="f-cooldown.rate_limit_minute_seconds"]')
  const probeSeconds = () => view.get<HTMLInputElement>('input[id="f-cooldown.probe_interval_seconds"]')
  const congestionWindow = () => view.get<HTMLInputElement>('input[id="f-cooldown.congestion_window_seconds"]')

  for (const invalid of ['-1', '86401', '1.5', '']) {
    await minuteSeconds().setValue(invalid)
    expect(minuteSeconds().attributes('aria-invalid')).toBe('true')
    expect(saveButton().element.disabled).toBe(true)
  }
  await minuteSeconds().setValue('0')
  expect(minuteSeconds().attributes('aria-invalid')).toBeUndefined()

  await probeSeconds().setValue('3601')
  expect(probeSeconds().attributes('aria-invalid')).toBe('true')
  expect(saveButton().element.disabled).toBe(true)
  await probeSeconds().setValue('45')
  expect(probeSeconds().attributes('aria-invalid')).toBeUndefined()

  await congestionWindow().setValue('301')
  expect(congestionWindow().attributes('aria-invalid')).toBe('true')
  expect(saveButton().element.disabled).toBe(true)
  await congestionWindow().setValue('0')
  expect(congestionWindow().attributes('aria-invalid')).toBeUndefined()

  expect(saveButton().element.disabled).toBe(false)
  expect(view.get('.save-bar').text()).toContain('3 项未保存的更改')

  const validate = view.findAll('button').find((button) => button.text() === '校验')!
  await validate.trigger('click')
  await flushPromises()
  expect(backend.post).toHaveBeenCalledWith('/config/validate', {
    cooldown: {
      rate_limit_minute_seconds: 0,
      probe_interval_seconds: 45,
      congestion_window_seconds: 0,
    },
  })
  expect(view.text()).toContain('校验通过，保存后立即生效')

  await saveButton().trigger('click')
  await flushPromises()
  expect(backend.patch).toHaveBeenLastCalledWith('/config', {
    cooldown: {
      rate_limit_minute_seconds: 0,
      probe_interval_seconds: 45,
      congestion_window_seconds: 0,
    },
  })
})

it('includes changed cooldown fields in pendingDiff when a restart is pending', async () => {
  const saved: Config = {
    ...config,
    port: 18452,
    cooldown: {
      enabled: true,
      rate_limit_minute_seconds: 90,
      rate_limit_model_seconds: 20,
      rate_limit_day_seconds: 60,
      daily_reset_cooldown_enabled: true,
      permission_seconds: 300,
      auth_seconds: 300,
      respect_retry_after: false,
      probe_interval_seconds: 20,
      congestion_window_seconds: 30,
    },
  }
  backend.get.mockResolvedValue({
    config,
    saved_config: saved,
    restart_required: true,
    config_file: 'config.json',
  })
  const view = await show()
  expect(view.text()).toContain('有已保存但尚未生效的配置')
  expect(view.text()).toContain('端口')
  expect(view.text()).toContain('每分钟限流冷却')
  expect(view.text()).toContain('尊重上游 Retry-After')
})

it('marks only the 7 startup fields as restart-required and treats hot-reloaded limits as immediate', async () => {
  const view = await show()
  const restartLabels = view
    .findAll('.setting')
    .filter((row) => row.find('.badge.outline').exists() && row.find('.badge.outline').text() === '需重启')
    .map((row) => row.find('label').attributes('for'))
  expect(restartLabels.sort()).toEqual([
    'f-bind',
    'f-browser_executable',
    'f-browser_proxy_relay',
    'f-data_dir',
    'f-headless',
    'f-port',
    'f-proxy',
  ])
})

it('validates relay_bytes <= object_bytes, admission_memory_bytes >= request_bytes, and non-empty data_dir', async () => {
  const view = await show()
  const dataDir = () => view.get<HTMLInputElement>('input[id="f-data_dir"]')
  await dataDir().setValue('   ')
  expect(dataDir().attributes('aria-invalid')).toBe('true')
  expect(saveButton().element.disabled).toBe(true)
  await dataDir().setValue('data')
  expect(dataDir().attributes('aria-invalid')).toBeUndefined()

  const relayBytes = () => view.get<HTMLInputElement>('input[id="f-limits.relay_bytes"]')
  await relayBytes().setValue(String(67108864 + 1))
  expect(relayBytes().attributes('aria-invalid')).toBe('true')
  expect(saveButton().element.disabled).toBe(true)
  await relayBytes().setValue('1048576')
  expect(relayBytes().attributes('aria-invalid')).toBeUndefined()

  const admissionBytes = () => view.get<HTMLInputElement>('input[id="f-limits.admission_memory_bytes"]')
  await admissionBytes().setValue(String(33554432 - 1))
  expect(admissionBytes().attributes('aria-invalid')).toBe('true')
  expect(saveButton().element.disabled).toBe(true)
  await admissionBytes().setValue('268435456')
  expect(admissionBytes().attributes('aria-invalid')).toBeUndefined()
})

it('validates and patches new top-level, limits, cooldown, downloads, catalogs, and api_origins fields', async () => {
  const view = await show()

  // Selects and new top-level fields.
  const backendSelect = view.get<HTMLSelectElement>('select[id="f-default_account_backend"]')
  const safetySelect = view.get<HTMLSelectElement>('select[id="f-default_safety_threshold"]')
  const exposeToggle = view.get<HTMLInputElement>('input[aria-label="模型列表展开搜索变体"]')
  const failover = view.get<HTMLInputElement>('input[id="f-backend_failover_seconds"]')
  const retention = view.get<HTMLInputElement>('input[id="f-request_retention_days"]')

  await backendSelect.setValue('spidermonkey')
  await safetySelect.setValue('BLOCK_ONLY_HIGH')
  await exposeToggle.setValue(false)
  await failover.setValue('604801')
  expect(failover.attributes('aria-invalid')).toBe('true')
  await failover.setValue('3600')
  expect(failover.attributes('aria-invalid')).toBeUndefined()

  await retention.setValue('0')
  expect(retention.attributes('aria-invalid')).toBe('true')
  await retention.setValue('3651')
  expect(retention.attributes('aria-invalid')).toBe('true')
  await retention.setValue('180')
  expect(retention.attributes('aria-invalid')).toBeUndefined()

  // New limits and cooldown.terms_seconds.
  const maxConn = view.get<HTMLInputElement>('input[id="f-limits.max_connections"]')
  const httpRead = view.get<HTMLInputElement>('input[id="f-limits.http_read_seconds"]')
  const toolReg = view.get<HTMLInputElement>('input[id="f-limits.tool_registry_size"]')
  const termsSec = view.get<HTMLInputElement>('input[id="f-cooldown.terms_seconds"]')

  await maxConn.setValue('1025')
  expect(maxConn.attributes('aria-invalid')).toBe('true')
  await maxConn.setValue('64')
  await httpRead.setValue('45')
  await toolReg.setValue('63')
  expect(toolReg.attributes('aria-invalid')).toBe('true')
  await toolReg.setValue('8192')
  await termsSec.setValue('7200')

  // Downloads mirror & catalogs URL validation + offline mode.
  const mirror = view.get<HTMLInputElement>('input[id="f-downloads.github_mirror"]')
  const pricing = view.get<HTMLInputElement>('input[id="f-catalogs.pricing_url"]')
  const quota = view.get<HTMLInputElement>('input[id="f-catalogs.quota_url"]')

  for (const bad of [
    'http://mirror.example.com/',
    'http://sub.localhost:8080/',
    'http://100.64.0.1:8080/',
    'HTTPS://mirror.example.com/',
    'https://user:pass@mirror.example.com/',
    'https://mirror.example.com/?a=1',
    'https://mirror.example.com/#frag',
  ]) {
    await mirror.setValue(bad)
    expect(mirror.attributes('aria-invalid')).toBe('true')
    expect(saveButton().element.disabled).toBe(true)
  }
  await mirror.setValue('http://127.0.0.1:8080/{url}')
  expect(mirror.attributes('aria-invalid')).toBeUndefined()
  await mirror.setValue('https://mirror.example.com/{url}')
  expect(mirror.attributes('aria-invalid')).toBeUndefined()

  await pricing.setValue('http://public.example.com/pricing.json')
  expect(pricing.attributes('aria-invalid')).toBe('true')
  await pricing.setValue('')
  expect(pricing.attributes('aria-invalid')).toBeUndefined()

  await quota.setValue('http://192.168.1.10:8080/quota.json')
  expect(quota.attributes('aria-invalid')).toBeUndefined()

  // Inference api_origins textarea validation.
  const apiOrigins = view.get<HTMLTextAreaElement>('textarea[id="f-api-origins"]')
  await apiOrigins.setValue('https://bad.example.com/path')
  expect(apiOrigins.attributes('aria-invalid')).toBe('true')
  expect(saveButton().element.disabled).toBe(true)
  await apiOrigins.setValue('*\nhttps://chat.example.com:8443\n')
  expect(apiOrigins.attributes('aria-invalid')).toBeUndefined()

  // Model defaults wildcard hint is visible.
  expect(view.text()).toContain('"*"')

  expect(saveButton().element.disabled).toBe(false)
  await saveButton().trigger('click')
  await flushPromises()
  expect(backend.patch).toHaveBeenLastCalledWith('/config', {
    default_account_backend: 'spidermonkey',
    default_safety_threshold: 'BLOCK_ONLY_HIGH',
    expose_search_variants: false,
    backend_failover_seconds: 3600,
    request_retention_days: 180,
    api_origins: ['*', 'https://chat.example.com:8443'],
    limits: {
      max_connections: 64,
      http_read_seconds: 45,
      tool_registry_size: 8192,
    },
    cooldown: {
      terms_seconds: 7200,
    },
    downloads: {
      github_mirror: 'https://mirror.example.com/{url}',
    },
    catalogs: {
      pricing_url: '',
      quota_url: 'http://192.168.1.10:8080/quota.json',
    },
  })
})
