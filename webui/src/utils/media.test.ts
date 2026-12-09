// Copyright (c) 2026 ais2api contributors
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
import { mount } from '@vue/test-utils'
import { defineComponent } from 'vue'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { usePolling } from './media'

function setVisibility(state: DocumentVisibilityState) {
  Object.defineProperty(document, 'visibilityState', {
    value: state,
    configurable: true,
  })
}

beforeEach(() => {
  vi.useFakeTimers()
  setVisibility('visible')
})

afterEach(() => {
  vi.useRealTimers()
  setVisibility('visible')
})

describe('usePolling', () => {
  it('deduplicates overlapping in-flight tasks across intervals and visibility changes', async () => {
    const signals: AbortSignal[] = []
    let resolveCurrent: (() => void) | null = null
    const task = vi.fn((signal: AbortSignal) => {
      signals.push(signal)
      return new Promise<void>((resolve) => {
        resolveCurrent = resolve
      })
    })

    const Comp = defineComponent({
      setup() {
        usePolling(task, 1000)
        return () => null
      },
    })
    const wrapper = mount(Comp)

    // First interval fires and starts an in-flight promise
    await vi.advanceTimersByTimeAsync(1000)
    expect(task).toHaveBeenCalledTimes(1)

    // Subsequent ticks and visibilitychange events must not overlap while in flight
    await vi.advanceTimersByTimeAsync(3000)
    document.dispatchEvent(new Event('visibilitychange'))
    expect(task).toHaveBeenCalledTimes(1)

    // Complete the first task; next tick runs again
    resolveCurrent!()
    await Promise.resolve()
    await Promise.resolve()

    await vi.advanceTimersByTimeAsync(1000)
    expect(task).toHaveBeenCalledTimes(2)
    expect(signals[0].aborted).toBe(false)

    // Unmount aborts the signal and stops future ticks
    wrapper.unmount()
    expect(signals[0].aborted).toBe(true)
    await vi.advanceTimersByTimeAsync(5000)
    expect(task).toHaveBeenCalledTimes(2)
  })

  it('recovers after a rejected task and supports 0-arg tasks', async () => {
    let calls = 0
    const task = vi.fn(() => {
      calls++
      if (calls === 1) return Promise.reject(new Error('transient'))
      return Promise.resolve()
    })

    const Comp = defineComponent({
      setup() {
        usePolling(task, 500)
        return () => null
      },
    })
    const wrapper = mount(Comp)

    await vi.advanceTimersByTimeAsync(500)
    expect(task).toHaveBeenCalledTimes(1)

    // Next interval runs cleanly after the first rejection settled
    await vi.advanceTimersByTimeAsync(500)
    expect(task).toHaveBeenCalledTimes(2)

    wrapper.unmount()
  })
})
