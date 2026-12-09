// Copyright (c) 2026 ais2api contributors
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
import { mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it } from 'vitest'
import FDialog from './FDialog.vue'

const wrappers: VueWrapper[] = []

function mountDialog(open: boolean, title = 'Dialog') {
  const wrapper = mount(FDialog, {
    props: { open, title },
    global: { stubs: { Teleport: true } },
  })
  wrappers.push(wrapper)
  return wrapper
}

beforeEach(() => {
  document.body.style.overflow = ''
})

afterEach(() => {
  while (wrappers.length) wrappers.pop()!.unmount()
  document.body.style.overflow = ''
})

describe('FDialog scroll lock reference counting', () => {
  it('keeps body scroll locked when closing an inner nested dialog while outer remains open', async () => {
    const outer = mountDialog(true, 'Outer')
    expect(document.body.style.overflow).toBe('hidden')

    const inner = mountDialog(true, 'Inner')
    expect(document.body.style.overflow).toBe('hidden')

    await inner.setProps({ open: false })
    expect(document.body.style.overflow).toBe('hidden')

    inner.unmount()
    expect(document.body.style.overflow).toBe('hidden')

    await outer.setProps({ open: false })
    expect(document.body.style.overflow).toBe('')
  })

  it('does not unlock scroll when mounting or unmounting a closed dialog', async () => {
    const outer = mountDialog(true, 'Outer')
    expect(document.body.style.overflow).toBe('hidden')

    const closed = mountDialog(false, 'Closed')
    expect(document.body.style.overflow).toBe('hidden')

    closed.unmount()
    expect(document.body.style.overflow).toBe('hidden')

    outer.unmount()
    expect(document.body.style.overflow).toBe('')
  })

  it('preserves pre-existing body overflow when mounting and unmounting a never-opened dialog', () => {
    document.body.style.overflow = 'hidden'
    const closed = mountDialog(false, 'NeverOpened')
    expect(document.body.style.overflow).toBe('hidden')

    closed.unmount()
    expect(document.body.style.overflow).toBe('hidden')
  })

  it('restores body overflow when an open dialog unmounts directly', () => {
    const dialog = mountDialog(true, 'DirectUnmount')
    expect(document.body.style.overflow).toBe('hidden')

    dialog.unmount()
    expect(document.body.style.overflow).toBe('')
  })
})
