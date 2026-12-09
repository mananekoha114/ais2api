// Copyright (c) 2026 ais2api contributors
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
import { mount } from '@vue/test-utils'
import { expect, it } from 'vitest'
import TrendChart from './TrendChart.vue'
import EmptyState from './EmptyState.vue'
import { emptyTotal, type TrendSlot } from '../utils/usage'

const HOUR = 3_600_000, midnight = new Date(2026, 10, 29).getTime()
const slot = (index: number, success: number, failure = 0, nano = 0): TrendSlot => ({
  start: midnight + index * HOUR, end: midnight + (index + 1) * HOUR,
  total: { ...emptyTotal(), success, failure, priced: success, known_amount_nano: nano,
    usage: { promptTokenCount: success * 100, candidatesTokenCount: success * 10, totalTokenCount: success * 110 } },
})
const slots = [slot(0, 2, 1, 240000), slot(1, 0), slot(2, 5, 0, 600000)]
const chart = (metric: 'requests' | 'tokens' | 'cost' = 'requests', items = slots) =>
  mount(TrendChart, { props: { slots: items, unit: 'hour', metric } })

it('draws a bar per non-empty slot, a hit target and a table row per slot', () => {
  const view = chart()
  expect(view.findAll('path.bar')).toHaveLength(2)
  expect(view.findAll('rect.hit')).toHaveLength(3)
  expect(view.findAll('tbody tr')).toHaveLength(3)
  expect(view.findAll('.grid text').map(text => text.text())).toEqual(['0', '2', '4', '6'])
  expect(view.get('svg').attributes('aria-label')).toContain('合计 8 次请求，最高 5 次请求（02:00–03:00）')
  expect(view.get('tbody tr').text()).toContain('00:00–01:00')
})
it('redraws for another metric from the same slots', async () => {
  const view = chart()
  await view.setProps({ metric: 'tokens' })
  expect(view.get('svg').attributes('aria-label')).toContain('Tokens趋势，3 个时段，合计 770 Tokens')
  await view.setProps({ metric: 'cost' })
  expect(view.get('svg').attributes('aria-label')).toContain('合计 $0.00084')
  expect(view.findAll('.grid text').at(0)!.text()).toBe('$0')
  expect(view.findAll('path.bar')).toHaveLength(2)
})
it('shows the value first in a tooltip on hover and keyboard focus', async () => {
  const view = chart()
  await view.findAll('rect.hit')[2].trigger('mouseenter')
  expect(view.get('.tip strong').text()).toBe('5 次请求')
  expect(view.get('.tip').text()).toContain('02:00–03:00')
  expect(view.get('.tip').text()).toContain('成功 5 · 失败 0')
  expect(view.find('rect.column').exists()).toBe(true)
  await view.get('svg').trigger('mouseleave')
  expect(view.find('.tip').exists()).toBe(false)
  await view.get('svg').trigger('focus')
  expect(view.get('.tip strong').text()).toBe('5 次请求')
  await view.get('svg').trigger('keydown', { key: 'ArrowLeft' })
  expect(view.get('.tip strong').text()).toBe('0 次请求')
  await view.get('svg').trigger('keydown', { key: 'Home' })
  expect(view.get('.tip strong').text()).toBe('3 次请求')
  await view.get('svg').trigger('blur')
  expect(view.find('.tip').exists()).toBe(false)
})
it('shows an empty state instead of a flat chart', () => {
  const view = chart('requests', [slot(0, 0), slot(1, 0)])
  expect(view.findComponent(EmptyState).props('title')).toBe('暂无趋势')
  expect(view.find('svg.plot').exists()).toBe(false)
})
it('resets active selection without crashing when slots shrink below the active index', async () => {
  const view = chart()
  await view.findAll('rect.hit')[2].trigger('mouseenter')
  expect(view.find('rect.column').exists()).toBe(true)
  expect(view.get('.tip strong').text()).toBe('5 次请求')

  await view.setProps({ slots: [slot(0, 4)] })
  expect(view.find('rect.column').exists()).toBe(false)
  expect(view.find('.tip').exists()).toBe(false)
  expect(view.findAll('rect.hit')).toHaveLength(1)

  await view.findAll('rect.hit')[0].trigger('mouseenter')
  expect(view.find('rect.column').exists()).toBe(true)
  expect(view.get('.tip strong').text()).toBe('4 次请求')
})
