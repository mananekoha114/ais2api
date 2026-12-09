// Copyright (c) 2026 ais2api contributors
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
import { Storage } from 'happy-dom'
import { afterEach, describe, expect, it, vi } from 'vitest'

function restoreFreshStorage() {
  for (const name of ['localStorage', 'sessionStorage'] as const) {
    Object.defineProperty(globalThis, name, {
      value: new Storage(),
      configurable: true,
      writable: true,
    })
  }
}

afterEach(() => {
  restoreFreshStorage()
  vi.resetModules()
})

describe('session store resilience', () => {
  it('survives restricted Web Storage where accessing localStorage and sessionStorage throws SecurityError', async () => {
    vi.resetModules()
    for (const name of ['localStorage', 'sessionStorage'] as const) {
      Object.defineProperty(globalThis, name, {
        get() {
          throw new DOMException('Access denied', 'SecurityError')
        },
        configurable: true,
      })
    }

    const mod = await import('./session')
    expect(mod.session.adminKey).toBe('')
    expect(mod.session.baseUrl).toBe('')
    expect(mod.lastBaseUrl()).toBe('')

    expect(() => mod.signIn('http://127.0.0.1:18451', 'synthetic-key', true)).not.toThrow()
    expect(mod.session.adminKey).toBe('synthetic-key')
    expect(mod.session.baseUrl).toBe('http://127.0.0.1:18451')
    expect(mod.backendLabel.value).toBe('127.0.0.1:18451')

    expect(() => mod.signOut('expired')).not.toThrow()
    expect(mod.session.adminKey).toBe('')
    expect(mod.session.expiredReason).toBe('expired')
  })

  it('sanitizes corrupted persisted baseUrl during load and guards backendLabel against invalid URLs', async () => {
    restoreFreshStorage()
    localStorage.setItem(
      'ais2api.session',
      JSON.stringify({ baseUrl: 'http://[broken-host', adminKey: 'synthetic-key' }),
    )
    vi.resetModules()

    const mod = await import('./session')
    expect(mod.session.adminKey).toBe('synthetic-key')
    expect(mod.session.baseUrl).toBe('')
    expect(mod.backendLabel.value).toContain('（同源）')

    // Even if mutated directly in memory to a malformed URL, backendLabel must not throw
    mod.session.baseUrl = '://corrupted-url'
    expect(() => mod.backendLabel.value).not.toThrow()
    expect(mod.backendLabel.value).toBe('://corrupted-url')
  })

  it('handles corrupted JSON in storage without crashing even when removeItem throws', async () => {
    restoreFreshStorage()
    const flakyStorage = {
      getItem: () => '{not-valid-json',
      setItem: () => {
        throw new DOMException('Quota exceeded', 'QuotaExceededError')
      },
      removeItem: () => {
        throw new DOMException('Read-only storage', 'SecurityError')
      },
    }
    Object.defineProperty(globalThis, 'localStorage', {
      value: flakyStorage,
      configurable: true,
      writable: true,
    })
    vi.resetModules()

    const mod = await import('./session')
    expect(mod.session.adminKey).toBe('')
    expect(() => mod.signIn('http://127.0.0.1:18451', 'k', true)).not.toThrow()
    expect(() => mod.signOut()).not.toThrow()
  })
})
