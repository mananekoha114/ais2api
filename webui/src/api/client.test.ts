// Copyright (c) 2026 ais2api contributors
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { ApiError, api, describeError, runOperation, setDebugLogging } from './client'
import type { DebugLoggingState } from './types'
import { session, signIn, signOut } from '../stores/session'

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

const fetchMock = vi.fn()

beforeEach(() => {
  localStorage.clear()
  sessionStorage.clear()
  signOut()
  fetchMock.mockReset()
  vi.stubGlobal('fetch', fetchMock)
})

afterEach(() => {
  vi.useRealTimers()
  vi.unstubAllGlobals()
  signOut()
})

describe('api client session race protection', () => {
  it('ignores stale 401 responses after session.adminKey has rotated', async () => {
    signIn('', 'old-admin-key', false)

    let resolveStale!: (res: Response) => void
    fetchMock.mockReturnValueOnce(
      new Promise<Response>((resolve) => {
        resolveStale = resolve
      }),
    )

    const staleRequest = api.get('/status')
    // User changes password / rotates session key while the old poll is still in flight
    signIn('', 'new-strong-password', false)

    resolveStale(jsonResponse({ error: { message: 'unauthorized', reason: 'admin_authentication' } }, 401))
    await expect(staleRequest).rejects.toMatchObject({ status: 401, reason: 'admin_authentication' })

    expect(session.adminKey).toBe('new-strong-password')
    expect(session.expiredReason).toBe('')
  })

  it('signs out when a 401 belongs to the current active session key', async () => {
    signIn('', 'active-admin-key', false)
    fetchMock.mockResolvedValueOnce(jsonResponse({ error: { message: 'unauthorized', reason: 'admin_authentication' } }, 401))

    await expect(api.get('/status')).rejects.toMatchObject({ status: 401, reason: 'admin_authentication' })

    expect(session.adminKey).toBe('')
    expect(session.expiredReason).toBe('管理密钥已失效，请重新登录。')
  })

  it('ignores stale 403 admin_password_change_required responses after password change', async () => {
    signIn('', 'admin', false)
    session.mustChangePassword = true

    let resolveStale!: (res: Response) => void
    fetchMock.mockReturnValueOnce(
      new Promise<Response>((resolve) => {
        resolveStale = resolve
      }),
    )

    const staleRequest = api.get('/status')
    // Password change succeeds and rotates session key + clears mustChangePassword
    signIn('', 'rotated-strong-password', false)
    session.mustChangePassword = false

    resolveStale(jsonResponse({ error: { message: 'change password', reason: 'admin_password_change_required' } }, 403))
    await expect(staleRequest).rejects.toMatchObject({ status: 403, reason: 'admin_password_change_required' })

    expect(session.adminKey).toBe('rotated-strong-password')
    expect(session.mustChangePassword).toBe(false)
  })

  it('sets mustChangePassword when 403 admin_password_change_required matches current session key', async () => {
    signIn('', 'admin', false)
    session.mustChangePassword = false
    fetchMock.mockResolvedValueOnce(
      jsonResponse({ error: { message: 'change password', reason: 'admin_password_change_required' } }, 403),
    )

    await expect(api.get('/status')).rejects.toMatchObject({ status: 403, reason: 'admin_password_change_required' })

    expect(session.adminKey).toBe('admin')
    expect(session.mustChangePassword).toBe(true)
  })
})

describe('runOperation sleep abort handling', () => {
  it('removes abort listeners on normal timer completion without leaking across polls', async () => {
    vi.useFakeTimers()
    signIn('', 'active-admin-key', false)

    let pollCount = 0
    fetchMock.mockImplementation((_url: string, init?: RequestInit) => {
      if (init?.method === 'POST') return Promise.resolve(jsonResponse({ operation_id: 'op-1', status: 'running' }, 202))
      if (init?.method === 'DELETE') return Promise.resolve(jsonResponse({}))
      pollCount++
      if (pollCount < 5) return Promise.resolve(jsonResponse({ operation_id: 'op-1', status: 'running' }))
      return Promise.resolve(jsonResponse({ operation_id: 'op-1', status: 'done', result: { ok: true } }))
    })

    const controller = new AbortController()
    let activeAbortListeners = 0
    let removedAbortListeners = 0
    const origAdd = controller.signal.addEventListener.bind(controller.signal)
    const origRemove = controller.signal.removeEventListener.bind(controller.signal)
    vi.spyOn(controller.signal, 'addEventListener').mockImplementation((...args: Parameters<AbortSignal['addEventListener']>) => {
      if (args[0] === 'abort') activeAbortListeners++
      return origAdd(...args)
    })
    vi.spyOn(controller.signal, 'removeEventListener').mockImplementation((...args: Parameters<AbortSignal['removeEventListener']>) => {
      if (args[0] === 'abort') {
        activeAbortListeners--
        removedAbortListeners++
      }
      return origRemove(...args)
    })

    const promise = runOperation<{ ok: boolean }>('/models/refresh', { signal: controller.signal })
    await vi.runAllTimersAsync()
    const result = await promise

    expect(result).toEqual({ ok: true })
    expect(pollCount).toBe(5)
    expect(removedAbortListeners).toBe(5)
    expect(activeAbortListeners).toBe(0)
  })

  it('short-circuits with AbortError immediately when signal is already aborted before sleep', async () => {
    signIn('', 'active-admin-key', false)
    const controller = new AbortController()
    const addSpy = vi.spyOn(controller.signal, 'addEventListener')

    fetchMock.mockImplementation((_url: string, init?: RequestInit) => {
      if (init?.method === 'POST') {
        // Abort right before runOperation enters its first sleep()
        controller.abort()
        return Promise.resolve(jsonResponse({ operation_id: 'op-2', status: 'running' }, 202))
      }
      if (init?.method === 'DELETE') return Promise.resolve(jsonResponse({}))
      return Promise.resolve(jsonResponse({}))
    })

    await expect(runOperation('/models/refresh', { signal: controller.signal })).rejects.toMatchObject({
      name: 'AbortError',
    })
    // sleep() short-circuited without registering an abort listener
    expect(addSpy).not.toHaveBeenCalled()
  })
})

describe('describeError proxy pool reason mapping', () => {
  it('maps proxy pool reason codes to localized Chinese messages', () => {
    expect(describeError(new ApiError('exhausted', 503, 'proxy_pool_exhausted'))).toContain('代理池中没有可用的健康节点')
    expect(describeError(new ApiError('busy', 429, 'proxy_check_in_progress'))).toContain('已有代理池检测正在运行')
    expect(describeError(new ApiError('invalid', 400, 'invalid_proxy_id'))).toContain('代理 ID 无效')
    expect(describeError(new ApiError('missing', 404, 'proxy_not_found'))).toContain('未找到指定的代理节点')
    expect(describeError(new ApiError('unsupported', 400, 'cookie_account_unsupported'))).toBe('AI Studio 不支持此账号。')
    expect(describeError(new ApiError('blocked', 403, 'region_blocked'))).toBe('当前地区无法使用 AI Studio。')
  })
})

describe('setDebugLogging', () => {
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

  it('POSTs /api/admin/v1/diagnostics/debug-logging with duration_minutes when enabling', async () => {
    signIn('', 'active-admin-key', false)
    fetchMock.mockResolvedValueOnce(jsonResponse(activeState))

    const result = await setDebugLogging({ enabled: true, duration_minutes: 10 })

    expect(result).toEqual(activeState)
    expect(fetchMock).toHaveBeenCalledTimes(1)
    const [url, init] = fetchMock.mock.calls[0] as [string, RequestInit]
    expect(url).toBe('/api/admin/v1/diagnostics/debug-logging')
    expect(init.method).toBe('POST')
    expect(JSON.parse(String(init.body))).toEqual({ enabled: true, duration_minutes: 10 })
  })

  it('POSTs duration_seconds when enabling with seconds', async () => {
    signIn('', 'active-admin-key', false)
    fetchMock.mockResolvedValueOnce(jsonResponse({ ...activeState, duration_seconds: 300, remaining_seconds: 300 }))

    await setDebugLogging({ enabled: true, duration_seconds: 300 })

    const [, init] = fetchMock.mock.calls[0] as [string, RequestInit]
    expect(JSON.parse(String(init.body))).toEqual({ enabled: true, duration_seconds: 300 })
  })

  it('POSTs strictly { enabled: false } without duration fields when disabling', async () => {
    signIn('', 'active-admin-key', false)
    fetchMock.mockResolvedValueOnce(jsonResponse(inactiveState))

    const result = await setDebugLogging({ enabled: false })

    expect(result).toEqual(inactiveState)
    const [url, init] = fetchMock.mock.calls[0] as [string, RequestInit]
    expect(url).toBe('/api/admin/v1/diagnostics/debug-logging')
    expect(init.method).toBe('POST')
    const sent = JSON.parse(String(init.body)) as Record<string, unknown>
    expect(sent).toEqual({ enabled: false })
    expect('duration_minutes' in sent).toBe(false)
    expect('duration_seconds' in sent).toBe(false)
  })
})
