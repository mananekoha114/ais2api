// Copyright (c) 2026 ais2api contributors
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import ConfigView from './ConfigView.vue'
import { ApiError } from '../api/client'
import type { Config, ProxyPoolStatus } from '../api/types'
import { confirmState, settleConfirm, toasts } from '../stores/ui'

const backend = vi.hoisted(() => ({ get: vi.fn(), patch: vi.fn(), post: vi.fn() }))
vi.mock('../api/client', async () => {
  const actual = await vi.importActual<typeof import('../api/client')>('../api/client')
  return {
    ...actual,
    api: backend,
  }
})

let config: Config
let proxyPoolStatus: ProxyPoolStatus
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
  proxyPoolStatus = {
    enabled: false,
    failover_policy: 'strict',
    health_check_interval_seconds: 300,
    proxies: [],
  }
  toasts.splice(0)
  backend.get.mockReset().mockImplementation(async (path: string) => {
    if (path === '/proxies') return proxyPoolStatus
    return { config, restart_required: false, config_file: 'config.json' }
  })
  backend.patch.mockReset().mockImplementation(async (_path: string, patch: Config) => {
    config = {
      ...config,
      ...patch,
      limits: { ...config.limits, ...patch.limits },
      ...(patch.cooldown ? { cooldown: { ...config.cooldown, ...patch.cooldown } } : {}),
      ...(patch.logging ? { logging: { ...config.logging, ...patch.logging } } : {}),
      ...(patch.downloads ? { downloads: { ...config.downloads, ...patch.downloads } } : {}),
      ...(patch.catalogs ? { catalogs: { ...config.catalogs, ...patch.catalogs } } : {}),
      ...(patch.proxy_pool ? { proxy_pool: { ...config.proxy_pool, ...patch.proxy_pool } } : {}),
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

it('renders proxy pool defaults without unsaved changes and validates scalar ranges', async () => {
  const view = await show()
  expect(view.text()).toContain('代理池')
  const enabledToggle = view.get<HTMLInputElement>('input[aria-label="启用代理池"]')
  const failoverSelect = view.get<HTMLSelectElement>('select[id="f-proxy_pool.failover_policy"]')
  const intervalInput = view.get<HTMLInputElement>('input[id="f-proxy_pool.health_check_interval_seconds"]')
  const timeoutInput = view.get<HTMLInputElement>('input[id="f-proxy_pool.health_check_timeout_seconds"]')
  const urlInput = view.get<HTMLInputElement>('input[id="f-proxy_pool.health_check_url"]')
  const thresholdInput = view.get<HTMLInputElement>('input[id="f-proxy_pool.failure_threshold"]')
  const recoveryInput = view.get<HTMLInputElement>('input[id="f-proxy_pool.recovery_seconds"]')

  expect(enabledToggle.element.checked).toBe(false)
  expect(failoverSelect.element.value).toBe('strict')
  expect(intervalInput.element.value).toBe('300')
  expect(timeoutInput.element.value).toBe('10')
  expect(urlInput.element.value).toBe('https://www.gstatic.com/generate_204')
  expect(thresholdInput.element.value).toBe('3')
  expect(recoveryInput.element.value).toBe('300')
  expect(view.find('.save-bar').exists()).toBe(false)

  // Interval must be 0 or 30..86400.
  await intervalInput.setValue('15')
  expect(intervalInput.attributes('aria-invalid')).toBe('true')
  expect(saveButton().element.disabled).toBe(true)
  await intervalInput.setValue('0')
  expect(intervalInput.attributes('aria-invalid')).toBeUndefined()
  await intervalInput.setValue('60')
  expect(intervalInput.attributes('aria-invalid')).toBeUndefined()

  // Timeout 1..60, threshold 1..20, recovery 10..86400, health_check_url non-empty HTTPS or private HTTP.
  await timeoutInput.setValue('61')
  expect(timeoutInput.attributes('aria-invalid')).toBe('true')
  await timeoutInput.setValue('15')
  await thresholdInput.setValue('21')
  expect(thresholdInput.attributes('aria-invalid')).toBe('true')
  await thresholdInput.setValue('4')
  await recoveryInput.setValue('9')
  expect(recoveryInput.attributes('aria-invalid')).toBe('true')
  await recoveryInput.setValue('120')
  await urlInput.setValue('')
  expect(urlInput.attributes('aria-invalid')).toBe('true')
  await urlInput.setValue('http://public.example.com/check')
  expect(urlInput.attributes('aria-invalid')).toBe('true')
  await urlInput.setValue('https://probe.example.com/204')
  expect(urlInput.attributes('aria-invalid')).toBeUndefined()

  await enabledToggle.setValue(true)
  await failoverSelect.setValue('sticky_failover')

  expect(saveButton().element.disabled).toBe(false)
  await saveButton().trigger('click')
  await flushPromises()
  expect(backend.patch).toHaveBeenLastCalledWith('/config', {
    proxy_pool: {
      enabled: true,
      failover_policy: 'sticky_failover',
      health_check_interval_seconds: 60,
      health_check_timeout_seconds: 15,
      health_check_url: 'https://probe.example.com/204',
      failure_threshold: 4,
      recovery_seconds: 120,
    },
  })
  // Hot-reloadable: save succeeds without a restart warning and refreshes /proxies.
  expect(toasts.at(-1)?.title).toBe('配置已保存并生效')
  expect(backend.get.mock.calls.filter(([path]) => path === '/proxies').length).toBeGreaterThanOrEqual(2)
})

it('supports proxy node CRUD, redacted credential preservation, and client-side validation', async () => {
  config.proxy_pool = {
    enabled: true,
    failover_policy: 'strict',
    health_check_interval_seconds: 300,
    health_check_timeout_seconds: 10,
    health_check_url: 'https://www.gstatic.com/generate_204',
    failure_threshold: 3,
    recovery_seconds: 300,
    proxies: [
      {
        id: 'us-1',
        name: 'US Primary',
        url: 'http://***@proxy-us.example.com:8080',
        enabled: true,
        relay: null,
      },
    ],
  }
  proxyPoolStatus = {
    enabled: true,
    failover_policy: 'strict',
    health_check_interval_seconds: 300,
    proxies: [
      {
        id: 'us-1',
        name: 'US Primary',
        url_redacted: 'http://***@proxy-us.example.com:8080',
        has_credentials: true,
        enabled: true,
        relay: null,
        status: 'healthy',
        consecutive_failures: 0,
        last_checked_at: 1_800_000_000,
        last_success_at: 1_800_000_000,
        last_latency_ms: 42,
        unhealthy_until: 0,
        last_error: '',
        bound_accounts: 2,
      },
    ],
  }

  const view = await show()
  expect(view.text()).toContain('已保存凭据')
  expect(view.text()).toContain('42 ms')
  expect(view.text()).toContain('绑定 2 个账号')
  expect(view.text()).toContain('保持脱敏地址不变可保留密码')

  // Modifying host while keeping ***@ on existing node is rejected client-side.
  const firstUrl = view.get<HTMLInputElement>('input[aria-label="节点 1 代理地址"]')
  await firstUrl.setValue('http://***@other-host.example.com:8080')
  expect(firstUrl.attributes('aria-invalid')).toBe('true')
  expect(saveButton().element.disabled).toBe(true)

  // Restoring the exact redacted URL is valid (preserves stored credentials).
  await firstUrl.setValue('http://***@proxy-us.example.com:8080')
  expect(firstUrl.attributes('aria-invalid')).toBeUndefined()

  // Add a second node and validate reserved/duplicate IDs and redacted URLs on new entries.
  await view.get('button.proxy-add-btn').trigger('click')
  const secondCard = () => view.findAll('.proxy-node-card')[1]
  // Unsaved new entry cannot be probed before saving.
  expect(secondCard().get<HTMLButtonElement>('button.proxy-check-btn').element.disabled).toBe(true)
  expect(secondCard().text()).toContain('未保存')

  const secondId = secondCard().get<HTMLInputElement>('input[aria-label="节点 2 ID"]')
  const secondName = secondCard().get<HTMLInputElement>('input[aria-label="节点 2 名称"]')
  const secondUrl = secondCard().get<HTMLInputElement>('input[aria-label="节点 2 代理地址"]')
  const secondRelay = secondCard().get<HTMLSelectElement>('select[aria-label="节点 2 转发代理"]')

  await secondId.setValue('direct')
  expect(secondId.attributes('aria-invalid')).toBe('true')
  await secondId.setValue('us-1')
  expect(secondId.attributes('aria-invalid')).toBe('true')
  await secondId.setValue('bad id!')
  expect(secondId.attributes('aria-invalid')).toBe('true')
  await secondId.setValue('jp-1')
  expect(secondId.attributes('aria-invalid')).toBeUndefined()

  await secondUrl.setValue('socks5://***@proxy-jp.example.com:1080')
  expect(secondUrl.attributes('aria-invalid')).toBe('true')
  await secondUrl.setValue('socks5://user:pass@proxy-jp.example.com:1080')
  expect(secondUrl.attributes('aria-invalid')).toBeUndefined()

  await secondName.setValue('Tokyo Backup')
  await secondRelay.setValue('true')

  expect(saveButton().element.disabled).toBe(false)
  await saveButton().trigger('click')
  await flushPromises()
  expect(backend.patch).toHaveBeenLastCalledWith('/config', {
    proxy_pool: {
      proxies: [
        {
          id: 'us-1',
          name: 'US Primary',
          url: 'http://***@proxy-us.example.com:8080',
          enabled: true,
          relay: null,
        },
        {
          id: 'jp-1',
          name: 'Tokyo Backup',
          url: 'socks5://user:pass@proxy-jp.example.com:1080',
          enabled: true,
          relay: true,
        },
      ],
    },
  })

  // Remove the newly added node and save.
  await view.findAll('.proxy-node-card')[1].get('button.proxy-remove-btn').trigger('click')
  await saveButton().trigger('click')
  await flushPromises()
  expect(backend.patch).toHaveBeenLastCalledWith('/config', {
    proxy_pool: {
      proxies: [
        {
          id: 'us-1',
          name: 'US Primary',
          url: 'http://***@proxy-us.example.com:8080',
          enabled: true,
          relay: null,
        },
      ],
    },
  })
})

it('runs single-node and full-pool health checks and surfaces 429 proxy_check_in_progress', async () => {
  config.proxy_pool = {
    enabled: true,
    failover_policy: 'strict',
    proxies: [
      {
        id: 'us-1',
        name: 'US Node',
        url: 'http://proxy-us.example.com:8080',
        enabled: true,
        relay: null,
      },
    ],
  }
  proxyPoolStatus = {
    enabled: true,
    failover_policy: 'strict',
    health_check_interval_seconds: 300,
    proxies: [
      {
        id: 'us-1',
        name: 'US Node',
        url_redacted: 'http://proxy-us.example.com:8080',
        has_credentials: false,
        enabled: true,
        relay: null,
        status: 'unknown',
        consecutive_failures: 0,
        last_checked_at: 0,
        last_success_at: 0,
        last_latency_ms: 0,
        unhealthy_until: 0,
        last_error: '',
        bound_accounts: 1,
      },
    ],
  }

  let resolveCheck!: (value: ProxyPoolStatus) => void
  backend.post.mockImplementationOnce(
    () =>
      new Promise<ProxyPoolStatus>((resolve) => {
        resolveCheck = resolve
      }),
  )

  const view = await show()
  const singleBtn = view.get<HTMLButtonElement>('.proxy-node-card button.proxy-check-btn')
  const allBtn = view.get<HTMLButtonElement>('button.proxy-check-all-btn')
  expect(singleBtn.element.disabled).toBe(false)
  expect(allBtn.element.disabled).toBe(false)

  // Trigger single-node check and verify duplicate clicks are blocked while in flight.
  await singleBtn.trigger('click')
  expect(singleBtn.element.disabled).toBe(true)
  expect(allBtn.element.disabled).toBe(true)
  await singleBtn.trigger('click')
  expect(backend.post).toHaveBeenCalledTimes(1)
  expect(backend.post).toHaveBeenCalledWith('/proxies/check', { proxy_id: 'us-1' })

  resolveCheck({
    ...proxyPoolStatus,
    proxies: [
      {
        ...proxyPoolStatus.proxies[0],
        status: 'unhealthy',
        consecutive_failures: 3,
        last_checked_at: 1_800_000_010,
        last_latency_ms: 10002,
        last_error: 'connection_timeout',
      },
    ],
  })
  await flushPromises()
  expect(view.text()).toContain('不可用')
  expect(view.text()).toContain('connection_timeout')
  expect(view.text()).toContain('10002 ms')

  // Full-pool check returning 429 proxy_check_in_progress surfaces localized error.
  backend.post.mockRejectedValueOnce(new ApiError('Proxy check already running', 429, 'proxy_check_in_progress'))
  await allBtn.trigger('click')
  await flushPromises()
  expect(backend.post).toHaveBeenLastCalledWith('/proxies/check', {})
  expect(view.text()).toContain('已有代理池检测正在运行')
})

it('accepts unschemed host:port, rejects invalid URLs/relay-incompatible schemes and mixed-case reserved IDs', async () => {
  config.browser_proxy_relay = true
  const view = await show()

  await view.get('button.proxy-add-btn').trigger('click')
  const card = () => view.findAll('.proxy-node-card')[0]
  const idInput = card().get<HTMLInputElement>('input[aria-label="节点 1 ID"]')
  const urlInput = card().get<HTMLInputElement>('input[aria-label="节点 1 代理地址"]')
  const relaySelect = card().get<HTMLSelectElement>('select[aria-label="节点 1 转发代理"]')

  // Case-insensitive reserved IDs (Direct, GLOBAL, Auto) must be rejected.
  for (const reserved of ['Direct', 'GLOBAL', 'Auto']) {
    await idInput.setValue(reserved)
    expect(idInput.attributes('aria-invalid')).toBe('true')
    expect(saveButton().element.disabled).toBe(true)
  }
  await idInput.setValue('node-1')
  expect(idInput.attributes('aria-invalid')).toBeUndefined()

  // Bare host:port without scheme is treated as HTTP and allowed even when relay is inherited (true).
  await urlInput.setValue('127.0.0.1:7890')
  expect(urlInput.attributes('aria-invalid')).toBeUndefined()
  expect(saveButton().element.disabled).toBe(false)

  // Invalid port, path, query, fragment are rejected.
  for (const invalid of [
    'http://proxy.example.com:0',
    'http://proxy.example.com:70000',
    'http://proxy.example.com:8080/path',
    'http://proxy.example.com:8080?a=1',
    'http://proxy.example.com:8080#frag',
  ]) {
    await urlInput.setValue(invalid)
    expect(urlInput.attributes('aria-invalid')).toBe('true')
    expect(saveButton().element.disabled).toBe(true)
  }

  // Relay-incompatible schemes (https, socks4, socks4a) are rejected when effective relay is enabled.
  for (const incompatible of [
    'https://proxy.example.com:8443',
    'socks4://proxy.example.com:1080',
    'socks4a://proxy.example.com:1080',
  ]) {
    await urlInput.setValue(incompatible)
    expect(urlInput.attributes('aria-invalid')).toBe('true')
    expect(saveButton().element.disabled).toBe(true)
  }

  // socks5 and socks5h are supported by the relay.
  await urlInput.setValue('socks5h://proxy.example.com:1080')
  expect(urlInput.attributes('aria-invalid')).toBeUndefined()

  // Disabling relay on the node allows https://.
  await urlInput.setValue('https://proxy.example.com:8443')
  expect(urlInput.attributes('aria-invalid')).toBe('true')
  await relaySelect.setValue('false')
  expect(urlInput.attributes('aria-invalid')).toBeUndefined()
  expect(saveButton().element.disabled).toBe(false)
})

it('gates health checks on live config & unsaved edits, warns on degraded/unknown checks, and confirms deleting bound nodes', async () => {
  const liveConfig: Config = {
    ...config,
    proxy_pool: {
      enabled: true,
      failover_policy: 'strict',
      proxies: [
        { id: 'us-1', name: 'US Live', url: 'http://proxy-us.example.com:8080', enabled: true, relay: null },
      ],
    },
  }
  const savedConfig: Config = {
    ...liveConfig,
    port: 18452,
    proxy_pool: {
      ...liveConfig.proxy_pool,
      proxies: [
        { id: 'us-1', name: 'US Live', url: 'http://proxy-us.example.com:8080', enabled: true, relay: null },
        { id: 'jp-pending', name: 'JP Pending', url: 'http://proxy-jp.example.com:8080', enabled: true, relay: null },
      ],
    },
  }
  proxyPoolStatus = {
    enabled: true,
    failover_policy: 'strict',
    health_check_interval_seconds: 300,
    proxies: [
      {
        id: 'us-1',
        name: 'US Live',
        url_redacted: 'http://proxy-us.example.com:8080',
        has_credentials: false,
        enabled: true,
        relay: null,
        status: 'healthy',
        consecutive_failures: 0,
        last_checked_at: 1_800_000_000,
        last_success_at: 1_800_000_000,
        last_latency_ms: 35,
        unhealthy_until: 0,
        last_error: '',
        bound_accounts: 2,
      },
    ],
  }
  backend.get.mockImplementation(async (path: string) => {
    if (path === '/proxies') return proxyPoolStatus
    return { config: liveConfig, saved_config: savedConfig, restart_required: true, config_file: 'config.json' }
  })

  const view = await show()
  const cards = view.findAll('.proxy-node-card')
  expect(cards).toHaveLength(2)

  // Live node us-1 is checkable; jp-pending only exists in saved_config (not live) so its check is disabled.
  const usCheckBtn = cards[0].get<HTMLButtonElement>('button.proxy-check-btn')
  const jpCheckBtn = cards[1].get<HTMLButtonElement>('button.proxy-check-btn')
  const allCheckBtn = view.get<HTMLButtonElement>('button.proxy-check-all-btn')
  expect(usCheckBtn.element.disabled).toBe(false)
  expect(jpCheckBtn.element.disabled).toBe(true)
  expect(allCheckBtn.element.disabled).toBe(true)

  // Single-node check returning 'unknown' shows a warning toast reflecting actual status (not misleading success).
  backend.post.mockResolvedValueOnce({
    ...proxyPoolStatus,
    proxies: [{ ...proxyPoolStatus.proxies[0], status: 'unknown', last_error: '' }],
  })
  await usCheckBtn.trigger('click')
  await flushPromises()
  expect(toasts.at(-1)).toMatchObject({ severity: 'warning', title: '节点 us-1 检测完成' })
  expect(toasts.at(-1)?.message).toContain('当前状态为未检测')

  // Editing live node URL disables its check button with an unsaved-edit tooltip.
  const usUrl = cards[0].get<HTMLInputElement>('input[aria-label="节点 1 代理地址"]')
  await usUrl.setValue('http://proxy-us-2.example.com:8080')
  expect(usCheckBtn.element.disabled).toBe(true)
  expect(usCheckBtn.attributes('title')).toContain('未保存')

  // Removing a node with bound_accounts > 0 requires confirmation mentioning bound count and strict mode.
  await cards[0].get('button.proxy-remove-btn').trigger('click')
  expect(confirmState.open).toBe(true)
  expect(confirmState.request?.message).toContain('2 个账号')
  expect(confirmState.request?.message).toContain('strict')
  settleConfirm(false)
  await flushPromises()
  expect(view.findAll('.proxy-node-card')).toHaveLength(2)

  await cards[0].get('button.proxy-remove-btn').trigger('click')
  expect(confirmState.open).toBe(true)
  settleConfirm(true)
  await flushPromises()
  expect(view.findAll('.proxy-node-card')).toHaveLength(1)

  // Full-pool check toast warns when any enabled node is degraded (not a green success toast).
  view.unmount()
  wrapper = undefined
  config.proxy_pool = {
    enabled: true,
    failover_policy: 'strict',
    proxies: [{ id: 'us-1', name: 'US Live', url: 'http://proxy-us.example.com:8080', enabled: true, relay: null }],
  }
  backend.get.mockImplementation(async (path: string) => {
    if (path === '/proxies') return proxyPoolStatus
    return { config, restart_required: false, config_file: 'config.json' }
  })
  backend.post.mockResolvedValueOnce({
    ...proxyPoolStatus,
    proxies: [{ ...proxyPoolStatus.proxies[0], status: 'degraded', consecutive_failures: 1, last_error: 'timeout' }],
  })
  const cleanView = await show()
  await cleanView.get<HTMLButtonElement>('button.proxy-check-all-btn').trigger('click')
  await flushPromises()
  expect(toasts.at(-1)).toMatchObject({ severity: 'warning', title: '代理池检测完成' })
  expect(toasts.at(-1)?.message).toContain('降级 1')
})

it('renders logging defaults cleanly without unsaved changes and marks none as restart-required', async () => {
  const view = await show()
  expect(view.text()).toContain('日志')
  expect(view.get<HTMLSelectElement>('select[id="f-logging.level"]').element.value).toBe('info')
  expect(view.get<HTMLSelectElement>('select[id="f-logging.http_audit"]').element.value).toBe('errors')
  expect(view.get<HTMLInputElement>('input[id="f-logging.rotate_mb"]').element.value).toBe('8')
  expect(view.get<HTMLInputElement>('input[id="f-logging.keep_files"]').element.value).toBe('2')
  expect(view.get<HTMLInputElement>('input[aria-label="镜像写入 service.log"]').element.checked).toBe(false)
  expect(view.text()).toContain('service.log')
  expect(view.find('.save-bar').exists()).toBe(false)

  const loggingSection = view.findAll('section.settings-group').find((s) => s.find('h3').text() === '日志')!
  expect(loggingSection.find('.badge.outline').exists()).toBe(false)
  expect(loggingSection.text()).not.toContain('不落盘')
  expect(loggingSection.text()).toContain('期间产生的日志仍会写入日志文件')
})

it('validates logging rotate_mb (1..128) and keep_files (1..10), tracks dirty count, and sends hot-reload partial PATCH', async () => {
  config.logging = {
    level: 'info',
    http_audit: 'errors',
    rotate_mb: 8,
    keep_files: 2,
    mirror_to_service_log: false,
  }
  const view = await show()
  const levelSelect = () => view.get<HTMLSelectElement>('select[id="f-logging.level"]')
  const auditSelect = () => view.get<HTMLSelectElement>('select[id="f-logging.http_audit"]')
  const rotateMb = () => view.get<HTMLInputElement>('input[id="f-logging.rotate_mb"]')
  const keepFiles = () => view.get<HTMLInputElement>('input[id="f-logging.keep_files"]')
  const mirrorToggle = () => view.get<HTMLInputElement>('input[aria-label="镜像写入 service.log"]')

  // Validate rotate_mb bounds (1..128)
  for (const invalid of ['0', '-1', '129', '8.5', '']) {
    await rotateMb().setValue(invalid)
    expect(rotateMb().attributes('aria-invalid')).toBe('true')
    expect(saveButton().element.disabled).toBe(true)
  }
  await rotateMb().setValue('1')
  expect(rotateMb().attributes('aria-invalid')).toBeUndefined()
  await rotateMb().setValue('128')
  expect(rotateMb().attributes('aria-invalid')).toBeUndefined()
  await rotateMb().setValue('32')
  expect(rotateMb().attributes('aria-invalid')).toBeUndefined()

  // Validate keep_files bounds (1..10)
  for (const invalid of ['0', '-2', '11', '2.5', '']) {
    await keepFiles().setValue(invalid)
    expect(keepFiles().attributes('aria-invalid')).toBe('true')
    expect(saveButton().element.disabled).toBe(true)
  }
  await keepFiles().setValue('1')
  expect(keepFiles().attributes('aria-invalid')).toBeUndefined()
  await keepFiles().setValue('10')
  expect(keepFiles().attributes('aria-invalid')).toBeUndefined()
  await keepFiles().setValue('5')
  expect(keepFiles().attributes('aria-invalid')).toBeUndefined()

  await levelSelect().setValue('warn')
  await auditSelect().setValue('all')
  await mirrorToggle().setValue(true)

  expect(saveButton().element.disabled).toBe(false)
  expect(view.get('.save-bar').text()).toContain('5 项未保存的更改')

  const validate = view.findAll('button').find((button) => button.text() === '校验')!
  await validate.trigger('click')
  await flushPromises()
  expect(backend.post).toHaveBeenCalledWith('/config/validate', {
    logging: {
      level: 'warn',
      http_audit: 'all',
      rotate_mb: 32,
      keep_files: 5,
      mirror_to_service_log: true,
    },
  })
  expect(view.text()).toContain('校验通过，保存后立即生效')

  await saveButton().trigger('click')
  await flushPromises()
  expect(backend.patch).toHaveBeenLastCalledWith('/config', {
    logging: {
      level: 'warn',
      http_audit: 'all',
      rotate_mb: 32,
      keep_files: 5,
      mirror_to_service_log: true,
    },
  })
  expect(toasts.at(-1)).toMatchObject({ severity: 'success', title: '配置已保存并生效' })
  expect(view.text()).not.toContain('有已保存但尚未生效的配置')
  expect(view.find('.save-bar').exists()).toBe(false)

  // Partial PATCH sends only the single changed logging field
  await levelSelect().setValue('error')
  expect(view.get('.save-bar').text()).toContain('1 项未保存的更改')
  await saveButton().trigger('click')
  await flushPromises()
  expect(backend.patch).toHaveBeenLastCalledWith('/config', {
    logging: { level: 'error' },
  })
})
