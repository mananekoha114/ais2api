// Copyright (c) 2026 ais2api contributors
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
import { afterEach, expect, it } from 'vitest'
import type { UsageBucket } from '../api/types'
import { attemptLabel, attemptsSummary, chooseBucketSeconds, dollars, emptyTotal, maxTrendSpan, mergeBuckets, niceTicks, trendUnit,
  trendValue, trendWindow, usageBounds } from './usage'
const originalTimezone = process.env.TZ
it('distinguishes continuations from retries and keeps legacy labels', () => {
  expect(attemptsSummary([{ kind: 'initial', error: 'permission_denied' }, { kind: 'retry', error: '' },
    { kind: 'continuation', error: '' }])).toBe('共 3 次执行 · 1 次失败重试 · 1 次自动续接')
  expect(attemptLabel({ kind: 'continuation' }, 2)).toBe('第 3 次执行 · 自动续接')
  expect(attemptLabel({ kind: 'continuation_retry' }, 3)).toBe('第 4 次执行 · 续接重试')
  expect(attemptsSummary([{ kind: 'initial', error: '' }, { kind: 'continuation', error: 'permission_denied' },
    { kind: 'continuation_retry', error: '' }])).toBe('共 3 次执行 · 1 次自动续接 · 1 次续接重试')
  expect(attemptLabel({}, 0)).toBe('尝试 1')
  expect(attemptsSummary([{ error: 'permission_denied' }, { error: '' }])).toBe('共 2 次尝试 · 首次权限错误，随后再次执行')
})
afterEach(() => { if (originalTimezone === undefined) delete process.env.TZ; else process.env.TZ = originalTimezone })

it('uses local calendar days across both DST transitions', () => {
  process.env.TZ = 'America/New_York'
  const spring = usageBounds('today', new Date(2026, 2, 8, 12))
  const fall = usageBounds('today', new Date(2026, 10, 1, 12))
  expect(spring.to! - spring.from!).toBe(23 * 3600000)
  expect(fall.to! - fall.from!).toBe(25 * 3600000)
  const week = usageBounds('week', new Date(2026, 2, 9, 12))
  expect(new Date(week.from!).getDate()).toBe(3)
  expect(new Date(week.to!).getDate()).toBe(10)
})
it('recomputes today after midnight and validates custom inclusive dates', () => {
  const before = usageBounds('today', new Date(2026, 9, 29, 23, 59))
  const after = usageBounds('today', new Date(2026, 9, 30, 0, 1))
  expect(before.to).toBe(after.from)
  expect(usageBounds('yesterday', new Date(2026, 9, 30, 12))).toEqual(before)
  expect(usageBounds('custom', new Date(), '2026-10-29', '2026-10-29')).toEqual(before)
  expect(() => usageBounds('custom', new Date(), '2026-02-30', '2026-03-01')).toThrow('日期无效')
  expect(() => usageBounds('custom', new Date(), '2026-03-02', '2026-03-01')).toThrow('结束日期')
  expect(usageBounds('all')).toEqual({})
})
it('keeps unknown amounts distinct from zero and displays nanodollar precision', () => {
  expect(dollars(null)).toBe('未完整计价')
  expect(dollars(0)).toBe('$0')
  expect(dollars(1)).toBe('$0.000000001')
  expect(dollars(1250000000)).toBe('$1.25')
})

const HOUR = 3_600_000, MINUTE = 60_000
const bucket = (start: number, success: number): UsageBucket =>
  ({ ...emptyTotal(), start, success, known_amount_nano: success * 1000, usage: { totalTokenCount: success * 10 } })
const localDay = (year: number, month: number, day: number) =>
  ({ from: new Date(year, month, day).getTime(), to: new Date(year, month, day + 1).getTime() })
it('picks the widest bucket that keeps every local hour on a bucket edge', () => {
  for (const [zone, seconds] of [['America/New_York', 3600], ['Asia/Kolkata', 1800], ['Asia/Kathmandu', 900], ['UTC', 3600]] as const) {
    process.env.TZ = zone
    const { from, to } = localDay(2026, 10, 29)
    expect(chooseBucketSeconds(from, to), zone).toBe(seconds)
    expect(from % (seconds * 1000), zone).toBe(0)
  }
  process.env.TZ = 'America/New_York'
  expect(chooseBucketSeconds(new Date(2026, 0, 1).getTime(), new Date(2027, 0, 1).getTime())).toBe(3600)
  // Lord Howe Island switches between +10:30 and +11:00, so a whole year needs half-hour buckets.
  process.env.TZ = 'Australia/Lord_Howe'
  expect(chooseBucketSeconds(new Date(2026, 0, 1).getTime(), new Date(2027, 0, 1).getTime())).toBe(1800)
})
it('folds buckets into local hours, including 23 and 25 hour DST days', () => {
  process.env.TZ = 'America/New_York'
  const hours = (year: number, month: number, day: number) => {
    const { from, to } = localDay(year, month, day)
    expect(trendUnit(from, to)).toBe('hour')
    return mergeBuckets([], from, to, chooseBucketSeconds(from, to), 'hour', Infinity)
  }
  expect(hours(2026, 2, 8)).toHaveLength(23)
  expect(hours(2026, 10, 2)).toHaveLength(24)
  const fallBack = hours(2026, 10, 1)
  expect(fallBack).toHaveLength(25)
  expect(fallBack.slice(0, 4).map(slot => new Date(slot.start).getHours())).toEqual([0, 1, 1, 2])
  expect(fallBack.every(slot => slot.end - slot.start === HOUR)).toBe(true)

  process.env.TZ = 'Asia/Kolkata'
  const india = localDay(2026, 10, 29)
  const halves = mergeBuckets([bucket(india.from, 1), bucket(india.from + 30 * MINUTE, 2), bucket(india.from + 90 * MINUTE, 4)],
    india.from, india.to, 1800, 'hour', Infinity)
  expect(halves).toHaveLength(24)
  expect(halves.slice(0, 3).map(slot => slot.total.success)).toEqual([3, 4, 0])
  expect(halves[0].total).toMatchObject({ known_amount_nano: 3000, usage: { totalTokenCount: 30 } })
  expect(halves[0].end).toBe(india.from + HOUR)

  process.env.TZ = 'Asia/Kathmandu'
  const nepal = localDay(2026, 10, 29)
  const quarters = mergeBuckets([bucket(nepal.from + 45 * MINUTE, 1), bucket(nepal.from + HOUR, 2), bucket(nepal.to, 9)],
    nepal.from, nepal.to, 900, 'hour', Infinity)
  expect(quarters).toHaveLength(24)
  expect(quarters.slice(0, 2).map(slot => slot.total.success)).toEqual([1, 2])
  expect(quarters.reduce((sum, slot) => sum + slot.total.success, 0)).toBe(3)
})
it('zero-fills local days and stops at the current slot', () => {
  process.env.TZ = 'America/New_York'
  const now = new Date(2026, 10, 29, 10, 20)
  const today = usageBounds('today', now) as { from: number; to: number }
  const hours = mergeBuckets([bucket(today.from + 10 * HOUR, 1)], today.from, today.to, 3600, 'hour', now.getTime())
  expect(hours).toHaveLength(11)
  expect(hours.at(-1)).toMatchObject({ start: new Date(2026, 10, 29, 10).getTime(), end: new Date(2026, 10, 29, 11).getTime() })
  expect(hours.at(-1)!.total.success).toBe(1)

  const week = usageBounds('week', now) as { from: number; to: number }
  expect(trendUnit(week.from, week.to)).toBe('day')
  const days = mergeBuckets([bucket(week.from + 5 * HOUR, 2), bucket(new Date(2026, 10, 28, 23).getTime(), 3)],
    week.from, week.to, 3600, 'day', now.getTime())
  expect(days.map(slot => new Date(slot.start).getDate())).toEqual([23, 24, 25, 26, 27, 28, 29])
  expect(days.map(slot => slot.total.success)).toEqual([2, 0, 0, 0, 0, 3, 0])

  const month = usageBounds('month', now) as { from: number; to: number }
  const monthDays = mergeBuckets([], month.from, month.to, 3600, 'day', now.getTime())
  expect(monthDays).toHaveLength(29)
  expect(monthDays[0].end - monthDays[0].start).toBe(25 * HOUR)
})
it('limits the all-time window to 366 local days from retained detail', () => {
  process.env.TZ = 'America/New_York'
  const now = new Date(2026, 10, 29, 10)
  expect(trendWindow({ from: 1, to: 2 }, 0, now)).toEqual({ from: 1, to: 2, clipped: false })
  expect(trendWindow({}, new Date(2026, 10, 20, 15).getTime(), now))
    .toEqual({ from: new Date(2026, 10, 20).getTime(), to: new Date(2026, 10, 30).getTime(), clipped: false })
  expect(trendWindow({}, new Date(2026, 11, 3).getTime(), now).from).toBe(new Date(2026, 10, 29).getTime())
  const all = trendWindow({}, 1, now)
  expect(all).toEqual({ from: new Date(2025, 10, 29).getTime(), to: new Date(2026, 10, 30).getTime(), clipped: true })
  expect(all.to - all.from).toBeLessThanOrEqual(maxTrendSpan)
  expect(trendUnit(all.from, all.to)).toBe('day')
  expect(mergeBuckets([], all.from, all.to, chooseBucketSeconds(all.from, all.to), 'day', Infinity)).toHaveLength(366)
})
it('reads trend metrics and steps clean axis ticks', () => {
  const total = { ...emptyTotal(), success: 2, failure: 1, known_amount_nano: 7, usage: { promptTokenCount: 4, candidatesTokenCount: 1 } }
  expect([trendValue(total, 'requests'), trendValue(total, 'tokens'), trendValue(total, 'cost')]).toEqual([3, 5, 7])
  expect(niceTicks(0)).toEqual([0])
  expect(niceTicks(1)).toEqual([0, 1])
  expect(niceTicks(7)).toEqual([0, 2, 4, 6, 8])
  expect(niceTicks(95)).toEqual([0, 25, 50, 75, 100])
  expect(niceTicks(110000)).toEqual([0, 50000, 100000, 150000])
})
